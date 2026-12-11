using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // (1.0.1 package 5, item 11: divisions at sea, the plates ride
    // on the convoy) What the map shows of a troop convoy (UI/Map/ConvoyLayer draws it): the divisions aboard as their own plates at the
    // convoy's place instead of its dot, a thin tie to the group escorting it, the hover's lines; the enemy's, once identified, his diamond
    // plate with a size band over his convoy's dot. Read from the state a few times a second (the convoy layer's Refresh), nothing per frame.
    internal static class SeaPlates
    {
        // A division aboard as its plate shows it: name, type, a brigade or not, strength (%) and organisation (% of full; -1: no bars).
        internal sealed class Aboard
        {
            public string Name, Type;
            public bool Brigade;
            public double Strength = -1, Organisation = -1;
        }

        // A troop convoy: one carrying divisions (the divisions at sea, FrontState.Voyages; the game master's R2 convoys).
        public static bool Carries(TaskForce convoy) => convoy?.Convoy?.Troops == true;

        // The divisions aboard `convoy`, in their order: its voyages' divisions (`fronts` gives their organisation's full), else the R2 record's unit.
        public static List<Aboard> Of(CampaignState state, LandFronts fronts, TaskForce convoy)
        {
            var aboard = new List<Aboard>();
            if (!Carries(convoy) || state.Fronts == null)
                return aboard;
            foreach (DivisionVoyage v in state.Fronts.Voyages)
                if (v.GroupId == convoy.Id && v.Share < 0)
                {
                    DivisionState d = v.Division;
                    double full = fronts?.On == true ? fronts.Battle.FullOrganisation(d) : 0;
                    aboard.Add(new Aboard { Name = d.Name, Type = d.Type, Brigade = d.Brigade, Strength = d.Strength, Organisation = full > 0 ? Math.Min(100, 100 * d.Organisation / full) : -1 });
                }
            if (aboard.Count > 0)
                return aboard;
            foreach (FrontReinforcementState record in state.Fronts.Reinforcements.Values)
                foreach (TroopConvoyRecord u in record.Underway)
                    if (u.GroupId == convoy.Id)
                        aboard.Add(new Aboard { Name = u.Unit, Type = u.Type, Brigade = state.Definition.Reinforcement(convoy.Convoy.PoolName)?.brigade == true, Strength = 100, Organisation = 100 });
            return aboard;
        }

        // The groups of its side escorting it (an Escort mission on it: the player's order, or the AI's EscortTask), by id.
        public static List<TaskForce> Escorts(CampaignState state, TaskForce convoy) =>
            convoy == null ? new List<TaskForce>()
                : state.TaskForces.Where(t => t != convoy && t.SideId == convoy.SideId && t.Mission?.Kind == MissionKind.Escort && t.Mission.TargetId == convoy.Id)
                    .OrderBy(t => t.Id).ToList();

        // A plate's echelon mark: X for brigades only, else XX.
        public static string Mark(IReadOnlyList<Aboard> aboard) => aboard.Count > 0 && aboard.All(a => a.Brigade) ? "X" : "XX";

        // The enemy's mark and size band, as his land plates have them (FrontCounters' bands, FrontCorps.Band).
        public static (string Mark, string Band) EnemyBand(IReadOnlyList<Aboard> aboard)
        {
            double size = aboard.Sum(a => a.Brigade ? DivisionTemplateDefinition.BrigadeShare : 1);
            return (size < 0.75 ? "X" : size <= 1.5 ? "XX" : "XX+", FrontCorps.Band(size));
        }

        // Ships by class, the most first: "2 Knox, 1 Adams".
        public static string ByClass(IUnitCatalog catalog, IEnumerable<Hull> ships) =>
            string.Join(", ", ships.GroupBy(s => ClassName(catalog, s.UnitIni)).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal)
                .Select(g => $"{g.Count()} {g.Key}"));

        private static string ClassName(IUnitCatalog catalog, string unit)
        {
            string name = catalog?.DisplayName(unit) ?? unit;
            return string.IsNullOrEmpty(name) ? unit : name;
        }

        // Our troop convoy's hover: its name; its divisions; its escort by class (its own frigate and the groups escorting it);
        // its transports and speed; where and when it arrives.
        public static string Tip(CampaignState state, IUnitCatalog catalog, TaskForce convoy, IReadOnlyList<Aboard> aboard, IReadOnlyList<TaskForce> escorts)
        {
            var lines = new List<string> { convoy.Name };
            lines.Add(aboard.Count == 0 ? "No division aboard"
                : $"{aboard.Count} {(aboard.All(a => a.Brigade) ? "brigade" : "division")}{(aboard.Count == 1 ? "" : "s")}: {string.Join(", ", aboard.Select(a => a.Name))}");
            List<Hull> guards = convoy.Ships.Where(s => s.Id == convoy.Convoy.EscortId).Concat(escorts.SelectMany(t => t.Ships)).ToList();
            lines.Add(guards.Count == 0 ? "No escort" : $"Escort: {ByClass(catalog, guards)}");
            int transports = convoy.Convoy.Merchants(convoy).Count();
            lines.Add($"{transports} transport{(transports == 1 ? "" : "s")} · {convoy.SpeedKnots:0} kn");
            double[] hours = Movement.HoursToRoutePoints(convoy, state.Now);
            string port = state.Base(convoy.Convoy.ToBaseId)?.name ?? convoy.Convoy.ToBaseId;
            if (convoy.Convoy.Phase == ConvoyPhase.Returning)
                lines.Add($"Returning to {port}");
            else if (hours.Length > 0)
                lines.Add($"Arrives {port} {TimeText.At(state.Now.AddHours(hours[hours.Length - 1]), state.Now)} · in {hours[hours.Length - 1]:0} h");
            else
                lines.Add($"Arriving at {port}");
            return string.Join("\n", lines);
        }

        // ((Package 5: the enemy troop plate must not read the cargo live.) The enemy's troop convoy as the player knows it: its plate's
        // mark, band, type and the hover's troops line as they were when it was last in sight (the fog off: always). Kept by the caller in `seen`
        // (by convoy id; UI/Map/ConvoyLayer's, not saved), changed only while in sight. Null: never seen in sight since, or seen with nothing aboard
        // (no plate, no troops line): a convoy sunk or landed out of sight keeps what it was last seen with.
        internal sealed class EnemyCargo
        {
            public string Mark, Band, Type, Line;
        }

        private static readonly EnemyCargo Empty = new EnemyCargo();

        public static EnemyCargo EnemyKnown(CampaignState state, LandFronts fronts, TaskForce convoy, Dictionary<int, EnemyCargo> seen)
        {
            if (convoy == null || seen == null)
                return null;
            bool inSight = !DynamicCampaignMod.Core.Intel.ContactMarkers.Fogged(state, convoy) || state.IntelOf(state.PlayerSideId).Sees(convoy.Id, state.Now);
            if (inSight)
            {
                List<Aboard> aboard = Of(state, fronts, convoy);
                if (aboard.Count == 0)
                    seen[convoy.Id] = Empty;
                else
                {
                    var (mark, band) = EnemyBand(aboard);
                    seen[convoy.Id] = new EnemyCargo { Mark = mark, Band = band, Type = aboard[0].Type, Line = EnemyTroopsLine(aboard) };
                }
            }
            return seen.TryGetValue(convoy.Id, out EnemyCargo known) && known.Band != null ? known : null;
        }

        // The line the enemy's identified troop convoy adds to its contact's hover: "Troops: about 2 divisions".
        public static string EnemyTroopsLine(IReadOnlyList<Aboard> aboard)
        {
            string band = EnemyBand(aboard).Band;
            return band == "<1" ? "Troops: less than a division" : $"Troops: about {band} divisions";
        }
    }
}
