using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.AI
{
    // (0.22 R4: if an AI carrier can't reach a depot because it was lost or it deems it too dangerous (for example crossing
    // near Korea and Japan to get to Vladivostok) to get new aircraft, it may decide to go for another depot)
    // How dangerous a way by sea is for the AI, from what its side knows (its SideView's enemies, its memory, the enemy's bases
    // as seen: no cheating under the fog; (rework P1) the enemy's commanders plan on the truth, Intel/Knowledge.Truth), and its choice of
    // port by length and danger:
    // - the way: its sea route (NavGrid.FindPath), looked at every SampleNm along it;
    // - Threat, what is known within DangerNm of it, each counted once:
    //   - an enemy base (the fog doesn't hide where the enemy's bases are): BaseThreatOf its kind (an airfield or a naval base
    //     AirfieldThreat, a port PortThreat), and its forces: without the fog those there; under it, as its side last saw them
    //     (SideIntel.Bases, Invasions.LookAtBases: its flights within 50 nm), and if never seen (or that look is older than
    //     SeenHours) what such a base would hold (AssumedAircraft at an airfield, AssumedShips at a naval base, half at a port):
    //     its aircraft in AircraftUnit, its ships in port in ShipsUnit;
    //   - a known enemy surface group seen within KnownHours, its ships in GroupUnit (not a convoy known as such), a submarine
    //     SubmarineThreat, a flight seen within AirSeenHours AirThreat;
    //   - its own recent losses there (LossHours: its standing patrols' and strikes' aircraft lost, CapLosses and StrikeLosses,
    //     its convoys hit, ConvoyLosses with a place; (rework N4) its shipping sunk on its lanes, LaneState.Sinkings, an attack by its
    //     success), LossThreat each;
    // - its cost: the way's length × (1 + weight × threat): DepotWeight for a carrier sailing for a depot for aircraft
    //   (AiTask.GoHome), HomeWeight, lighter, for any group going home (its naval base's choice; that also weighs what the port
    //   can give it, AiTask.PortCover); the cheapest goes;
    // - one past Gauntlet is not sailed at all for a depot: the carrier holds in a safe port of its own (its magazine refilled
    //   there) rather than run it (tuned on Pacific 1985 under the fog, R4: from east of Tokyo the way to
    //   Vladivostok, past the whole of Japan's coast lined with the Allies' bases, weighs 6, Cam Ranh's 3; off Honshu's Pacific
    //   coast every depot's 7.5 or more; from the Korea Strait Shanghai's and Vladivostok's 3.5, Shanghai the nearer);
    // - on the way (Commander.Reroute) its way as it sails it (its route left, no search) is weighed again every RerouteHours;
    //   only once its threat has risen RiseThreat or more since its last look are the others looked for (a few a round,
    //   MaxReroutesPerPlan), and it is sent another way when that costs RerouteShare of the one it is on, or less.
    internal static class RouteDanger
    {
        public const double DangerNm = 250, SampleNm = 25, KnownHours = 24, AirSeenHours = 6, LossHours = 72, SeenHours = 72;
        public const double AirfieldThreat = 0.5, PortThreat = 0.25, AircraftUnit = 12, ShipsUnit = 4, GroupUnit = 4, SubmarineThreat = 0.5, AirThreat = 0.25, LossThreat = 0.5;
        public const int AssumedAircraft = 12, AssumedShips = 4;
        public const double DepotWeight = 1, HomeWeight = 0.5, Gauntlet = 5.5, RerouteHours = 3, RerouteShare = 0.8, RiseThreat = 0.5;
        public const int MaxReroutesPerPlan = 2;

        // An enemy base's own threat, by its kind.
        public static double BaseThreatOf(BaseDefinition b) => b.kind == BaseKind.Port ? PortThreat : AirfieldThreat;

        // A candidate port weighed: its way there, how long, how dangerous, what it costs.
        public sealed class Way
        {
            public BaseDefinition Port;
            public List<GeoPoint> Route;
            public double Nm, Threat, Cost;
        }

        // The ports a group could sail for, each with its way and cost (`weight`: DepotWeight or HomeWeight); those it can't reach
        // by sea left out.
        public static List<Way> Weigh(AiContext context, TaskForce group, IEnumerable<BaseDefinition> ports, double weight)
        {
            var ways = new List<Way>();
            // ((Audit L03) What its side knows of the enemy, once for all the ports: nothing changes it between them.)
            IReadOnlyList<KnownEnemy> enemies = null;
            foreach (BaseDefinition port in ports)
            {
                List<GeoPoint> route = context.Orders.Nav.FindPath(group.Position, context.State.Position(port));
                if (route == null)
                    continue;
                enemies ??= context.Enemies?.Invoke(group.SideId) ?? new List<KnownEnemy>();
                double nm = Length(route), threat = Threat(context, group.SideId, route, enemies);
                ways.Add(new Way { Port = port, Route = route, Nm = nm, Threat = threat, Cost = nm * (1 + weight * threat) });
            }
            return ways;
        }

        // (0.22 R4) A way as it is sailed: a group's route left (from where it is), weighed without a search (Commander.Reroute).
        // ((Audit L03) `enemies`: its side's known enemies as its round's view has them, not a view made again.)
        public static Way AsSailed(AiContext context, TaskForce group, BaseDefinition port, double weight, IReadOnlyList<KnownEnemy> enemies = null)
        {
            var route = new List<GeoPoint> { group.Position };
            route.AddRange(group.Route.Select(p => p.Point));
            double nm = Length(route), threat = Threat(context, group.SideId, route, enemies);
            return new Way { Port = port, Route = route, Nm = nm, Threat = threat, Cost = nm * (1 + weight * threat) };
        }

        public static double Length(List<GeoPoint> route)
        {
            double nm = 0;
            for (int i = 1; i < route.Count; i++)
                nm += GeoPoint.DistanceNm(route[i - 1], route[i]);
            return nm;
        }

        // The way's points, one every SampleNm.
        private static List<GeoPoint> Samples(IReadOnlyList<GeoPoint> route)
        {
            var points = new List<GeoPoint>();
            if (route.Count == 0)
                return points;
            points.Add(route[0]);
            for (int i = 1; i < route.Count; i++)
            {
                double leg = GeoPoint.DistanceNm(route[i - 1], route[i]);
                int steps = Math.Max(1, (int)Math.Ceiling(leg / SampleNm));
                double bearing = leg < 0.01 ? 0 : GeoPoint.BearingDeg(route[i - 1], route[i]);
                for (int k = 1; k <= steps; k++)
                    points.Add(k == steps ? route[i] : GeoPoint.Offset(route[i - 1], bearing, leg * k / steps));
            }
            return points;
        }

        // One enemy base's part in a way's threat (Threat sums it for each base within DangerNm of the way): its kind's own, and its forces as
        // `sideId` knows them (`fog`: as last seen lately, else what such a base would hold). ((1.0.5, A4) Also read by TopAirBase.)
        public static double BaseThreat(CampaignState state, string sideId, BaseDefinition b, string holder, bool fog)
        {
            double threat = BaseThreatOf(b);
            // (Under the fog its forces as last seen, lately; else what such a base would hold.)
            BaseSighting seen = fog && state.IntelOf(sideId).Bases.TryGetValue((state.Definition.ColocatedPort(b) ?? b).id, out BaseSighting s) && s.Holder == holder
                                && s.ForcesAt is DateTime at && (state.Now - at).TotalHours <= SeenHours ? s : null;
            if (b.kind == BaseKind.AirBase)
                threat += (!fog ? state.Squadrons.Where(q => q.BaseId == b.id && q.SideId == holder).Sum(q => q.Airframes.Count)
                           : seen?.Aircraft ?? AssumedAircraft) / AircraftUnit;
            else
                threat += (!fog ? state.TaskForces.Where(t => !t.AtSea && t.PortId == b.id && t.SideId == holder && t.Convoy == null).Sum(t => t.Ships.Count)
                           : seen?.ShipsInPort ?? (b.kind == BaseKind.NavalBase ? AssumedShips : AssumedShips / 2.0)) / ShipsUnit;
            return threat;
        }

        // ((1.0.5, A4: the allied capital groups name the air base that keeps them off) The enemy air base within DangerNm of the way weighing
        // most in its threat (BaseThreat), null: none.)
        public static BaseDefinition TopAirBase(CampaignState state, string sideId, IReadOnlyList<GeoPoint> route)
        {
            List<GeoPoint> samples = Samples(route);
            bool fog = Knowledge.Fogged(state, sideId);
            BaseDefinition top = null;
            double most = 0;
            foreach (BaseDefinition b in state.Definition.bases)
            {
                string holder = state.OwnerOf(b.id);
                if (b.kind != BaseKind.AirBase || holder == null || holder == sideId || !samples.Any(p => GeoPoint.DistanceNm(p, state.Position(b)) <= DangerNm))
                    continue;
                double t = BaseThreat(state, sideId, b, holder, fog);
                if (t > most)
                    (top, most) = (b, t);
            }
            return top;
        }

        // What its side knows of the enemy within DangerNm of the way (see the class).
        // ((Audit L03) `enemies`: as the caller has them already; null, its side's asked for.)
        public static double Threat(AiContext context, string sideId, IReadOnlyList<GeoPoint> route, IReadOnlyList<KnownEnemy> enemies = null)
        {
            CampaignState state = context.State;
            List<GeoPoint> samples = Samples(route);
            // ((Audit L03: every base, contact and loss walked the whole way) A point outside the way's band of latitude, grown by DangerNm (a
            // degree of latitude is 60 nm or a little more of great circle), is near none of it: not walked.)
            double south = double.MaxValue, north = double.MinValue;
            foreach (GeoPoint s in samples)
            {
                south = Math.Min(south, s.Lat);
                north = Math.Max(north, s.Lat);
            }
            double band = DangerNm / 60;
            bool Near(GeoPoint p)
            {
                if (p.Lat < south - band || p.Lat > north + band)
                    return false;
                for (int i = 0; i < samples.Count; i++)
                    if (GeoPoint.DistanceNm(samples[i], p) <= DangerNm)
                        return true;
                return false;
            }
            // ((Rework P1) The fog its side's commander plans under, Knowledge.Truth: none for the enemy's; the player's commanders' ways home
            // keep the campaign's fog.)
            bool fog = Knowledge.Fogged(state, sideId);
            double threat = 0;
            foreach (BaseDefinition b in state.Definition.bases)
            {
                string holder = state.OwnerOf(b.id);
                if (holder == null || holder == sideId || !Near(state.Position(b)))
                    continue;
                threat += BaseThreat(state, sideId, b, holder, fog);
            }
            foreach (KnownEnemy enemy in enemies ?? context.Enemies?.Invoke(sideId) ?? new List<KnownEnemy>())
            {
                // ((Rework A) A ship's or a submarine's contact counts a sixth as long, KnownHours over Contact.MapFactor (4 h): it sails 6x
                // on the map, and one a day old may be anywhere.)
                double hours = (state.Now - enemy.Seen).TotalHours * Contact.MapFactor(enemy.Kind);
                if (!Near(enemy.Position))
                    continue;
                if (enemy.Kind == ContactKind.Surface && hours <= KnownHours
                    && !(enemy.Identified && state.TaskForces.FirstOrDefault(t => t.Id == enemy.MoverId)?.Convoy != null))
                    threat += Math.Max(1, enemy.Count) / GroupUnit;
                else if (enemy.Kind == ContactKind.Submarine && hours <= KnownHours)
                    threat += SubmarineThreat;
                else if (enemy.Kind == ContactKind.Air && hours <= AirSeenHours)
                    threat += AirThreat;
            }
            SideAiState ai = context.Ai != null && context.Ai.SideId == sideId ? context.Ai
                : state.AiSides.TryGetValue(sideId, out SideAiState memory) ? memory : null;
            if (ai != null)
            {
                bool Lately(DateTime when) => (state.Now - when).TotalHours <= LossHours;
                threat += LossThreat * (ai.CapLosses.Count(l => Lately(l.When) && Near(l.At)) + ai.StrikeLosses.Count(l => Lately(l.When) && Near(l.At))
                                        + ai.ConvoyLosses.Count(l => Lately(l.When) && l.At is GeoPoint at && Near(at)));
            }
            // ((Rework N4) Its shipping sunk on its own lanes lately, its own losses (LaneState.Sinkings: an abstract attack's success, or real
            // merchants in a battle, LaneTraffic): LossThreat each, an attack by its success; its convoys' losses of old, the routine convoys
            // being gone.)
            if (state.SeaLanes != null)
                threat += LossThreat * state.SeaLanes.Sinkings.Where(s => s.SideId == sideId && (state.Now - s.When).TotalHours <= LossHours && Near(s.At))
                    .Sum(s => Math.Min(1, s.Weight));
            return threat;
        }
    }
}
