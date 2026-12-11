using System.Collections.Generic;
using System.Linq;

namespace DynamicCampaignMod.Core.Data
{
    // ((Rework P6, package A1) The campaign's list of the game master's big landings and the places
    // of its distractions (campaign.json "enemyLandings", "enemyDistractions", "outposts"): checked at load (Check: an entry that can't be used
    // is logged in LoadNotes and left out, never thrown; P6's "checked at load"), the side's list in its order (List), an opening's retry
    // (OpeningRetry), the minor places a distraction landing may take (MinorPlace), and a spared homeland (Homeland).
    // Read at load and by the plan only (never per step).
    public static class EnemyLandingPlaces
    {
        // The side's big landings in their order (the list's index is the place in this): the openings' retries left out.
        public static List<EnemyLandingDefinition> List(CampaignDefinition definition, string sideId) =>
            (definition?.enemyLandings ?? new List<EnemyLandingDefinition>()).Where(e => e.side == sideId && !e.opening).ToList();

        // ((Rework P6, D) The side's distraction places in their order (the list's index is the place in this).)
        public static List<EnemyDistractionDefinition> Distractions(CampaignDefinition definition, string sideId) =>
            (definition?.enemyDistractions ?? new List<EnemyDistractionDefinition>()).Where(e => e.side == sideId).ToList();

        // (The retry of the side's failed opening on `targetId`: its entry (the ports it starts from), null with none.)
        public static EnemyLandingDefinition OpeningRetry(CampaignDefinition definition, string sideId, string targetId) =>
            definition?.enemyLandings?.FirstOrDefault(e => e.side == sideId && e.opening && e.target == targetId);

        // ((Minor places only) A place a distraction's landing may take: a minor port (no depot, no yard) or an island
        // airfield with no port; never a depot, a yard or a naval base. (A beach is one too; a port where his ships lie is the plan's to see.)
        public static bool MinorPlace(CampaignDefinition definition, BaseDefinition b) =>
            b != null && !b.depot && !definition.IsYard(b.id) && (b.kind == BaseKind.Port || b.kind == BaseKind.AirBase && b.port == null);

        // (Whether the side's homeland is spared: it has "outposts" (Red Tide's and Red Storm Rising's player sides).)
        public static bool Spared(CampaignDefinition definition, string sideId) =>
            sideId != null && definition?.outposts != null && definition.outposts.TryGetValue(sideId, out List<string> list) && list != null && list.Count > 0;

        // A base of the side's listed as an outpost (an airfield by its port too: Sokol with Korsakov).
        public static bool Outpost(CampaignDefinition definition, string sideId, BaseDefinition b) =>
            Spared(definition, sideId) && b != null && (definition.outposts[sideId].Contains(b.id) || b.port != null && definition.outposts[sideId].Contains(b.port));

        // (In `sideId`'s spared homeland: inside its "territories" and no outpost of it. False where its homeland isn't spared.)
        public static bool Homeland(CampaignDefinition definition, string sideId, BaseDefinition b) =>
            b != null && Spared(definition, sideId) && definition.IsHomeOf(sideId, b.lat, b.lon) && !Outpost(definition, sideId, b);

        public static bool Homeland(CampaignDefinition definition, string sideId, double lat, double lon) =>
            Spared(definition, sideId) && definition.IsHomeOf(sideId, lat, lon);

        // The side a landing of `sideId`'s lands against (the campaign's other side; null with none).
        public static string Defender(CampaignDefinition definition, string sideId) => definition.sides.FirstOrDefault(s => s.id != sideId)?.id;

        // Checks the lists as the campaign loads: what can't be used is left out with a note in LoadNotes (why, which entry); a starting port
        // that is no port is dropped from its entry's "from" with a note. Never throws.
        public static void Check(CampaignDefinition definition)
        {
            definition.enemyLandings ??= new List<EnemyLandingDefinition>();
            definition.enemyDistractions ??= new List<EnemyDistractionDefinition>();
            definition.outposts ??= new Dictionary<string, List<string>>();
            List<string> notes = definition.LoadNotes;
            foreach (string side in definition.outposts.Keys.ToList())
            {
                List<string> list = definition.outposts[side] ?? new List<string>();
                if (definition.Side(side) == null)
                {
                    notes.Add($"\"outposts\" of unknown side \"{side}\": left out.");
                    definition.outposts.Remove(side);
                    continue;
                }
                foreach (string id in list.Where(id => definition.Base(id)?.side != side).ToList())
                    notes.Add($"\"outposts\" of {side}: \"{id}\" is no base of {side}'s at the start: left out.");
                definition.outposts[side] = list.Where(id => definition.Base(id)?.side == side).ToList();
            }
            definition.enemyLandings.RemoveAll(e =>
            {
                string why = e == null ? "an empty entry" : Refusal(definition, e);
                if (why != null)
                    notes.Add($"\"enemyLandings\" entry {Name(e?.name, e?.target, e?.beach)}: {why}: left out.");
                return why != null;
            });
            definition.enemyDistractions.RemoveAll(e =>
            {
                string why = e == null ? "an empty entry" : Refusal(definition, e);
                if (why != null)
                    notes.Add($"\"enemyDistractions\" entry {Name(e?.name, e?.target, e?.beach)}: {why}: left out.");
                return why != null;
            });
            foreach (EnemyLandingDefinition e in definition.enemyLandings)
                Ports(definition, e.side, e.from, $"\"enemyLandings\" entry {Name(e.name, e.target, e.beach)}");
            foreach (EnemyDistractionDefinition e in definition.enemyDistractions)
                Ports(definition, e.side, e.from, $"\"enemyDistractions\" entry {Name(e.name, e.target, e.beach)}");
        }

        private static string Name(string name, string target, EnemyBeachDefinition beach) => $"\"{name ?? target ?? beach?.name ?? "?"}\"";

        // A starting port: a port or naval base (whose it is at the start is the data test's to see: it may be the lander's later).
        private static void Ports(CampaignDefinition definition, string side, List<string> from, string what)
        {
            if (from == null)
                return;
            foreach (string id in from.Where(id => definition.Base(id) is not BaseDefinition b || b.kind == BaseKind.AirBase).ToList())
            {
                definition.LoadNotes.Add($"{what}: \"from\" \"{id}\" is no port: dropped.");
                from.Remove(id);
            }
        }

        private static string Refusal(CampaignDefinition definition, EnemyLandingDefinition e)
        {
            e.from ??= new List<string>();
            if (definition.Side(e.side ?? "") == null)
                return $"unknown side \"{e.side}\"";
            if (e.once != null && e.once != EnemyLandingDefinition.His)
                return $"\"once\" is \"{e.once}\"; \"{EnemyLandingDefinition.His}\" or left out";
            if (e.target == null && e.beach == null)
                return "neither a \"target\" nor a \"beach\"";
            BaseDefinition target = e.target == null ? null : definition.Base(e.target);
            if (e.target != null && target == null)
                return $"\"target\" \"{e.target}\" is no base";
            if (target != null && target.IsObjectiveExemptFor(e.side))
                return $"\"target\" \"{e.target}\" is \"notObjectiveFor\" {e.side}";
            if (e.beach != null && BeachRefusal(definition, e.beach) is string beach)
                return beach;
            string defender = Defender(definition, e.side);
            // (A big landing never on his spared homeland.)
            if (!e.opening && (Homeland(definition, defender, target) || e.beach != null && Homeland(definition, defender, e.beach.lat, e.beach.lon)))
                return $"a big landing on {defender}'s homeland, which is spared";
            if (e.opening && (target == null || !definition.invasions.Any(i => i.target == e.target && definition.forces.FirstOrDefault(f => f.name == i.landing)?.side == e.side)))
                return $"an \"opening\" retry with no opening landing of {e.side}'s on its \"target\"";
            return null;
        }

        private static string Refusal(CampaignDefinition definition, EnemyDistractionDefinition e)
        {
            e.from ??= new List<string>();
            if (definition.Side(e.side ?? "") == null)
                return $"unknown side \"{e.side}\"";
            if (!EnemyDistractionDefinition.Kinds.Contains(e.kind))
                return $"\"kind\" is \"{e.kind}\"; one of {string.Join(", ", EnemyDistractionDefinition.Kinds)}";
            if (e.once != null && e.once != EnemyLandingDefinition.His)
                return $"\"once\" is \"{e.once}\"; \"{EnemyLandingDefinition.His}\" or left out";
            BaseDefinition target = e.target == null ? null : definition.Base(e.target);
            if (e.target != null && target == null)
                return $"\"target\" \"{e.target}\" is no base";
            if (target != null && target.IsObjectiveExemptFor(e.side))
                return $"\"target\" \"{e.target}\" is \"notObjectiveFor\" {e.side}";
            string defender = Defender(definition, e.side);
            switch (e.kind)
            {
                case EnemyDistractionDefinition.Landing:
                    if ((target == null) == (e.beach == null))
                        return "a small landing needs a \"target\" or a \"beach\" (one)";
                    if (target != null && !MinorPlace(definition, target))
                        return $"\"{e.target}\" is no minor place (a depot, a yard or a naval base)";
                    if (e.beach != null && BeachRefusal(definition, e.beach) is string beach)
                        return beach;
                    bool home = target != null ? Homeland(definition, defender, target) : Homeland(definition, defender, e.beach.lat, e.beach.lon);
                    if (home != e.homeland)
                        return home ? $"in {defender}'s spared homeland without \"homeland\": true" : $"\"homeland\": true, but not in {defender}'s spared homeland";
                    return null;
                case EnemyDistractionDefinition.Feint:
                    return target == null || e.beach != null || e.point != null ? "a feint needs a \"target\" (only)" : e.homeland ? "\"homeland\" is for a small landing only" : null;
                default:
                    if (e.point == null || e.point.Length != 2 || !definition.bounds.Contains(e.point[0], e.point[1]) || target != null || e.beach != null)
                        return "a demonstration needs a \"point\" [lat, lon] inside the bounds (only)";
                    return e.homeland ? "\"homeland\" is for a small landing only" : null;
            }
        }

        // A beach's name, its region one of "landWar"'s, its point inside the bounds and the region's area.
        private static string BeachRefusal(CampaignDefinition definition, EnemyBeachDefinition beach)
        {
            if (string.IsNullOrWhiteSpace(beach.name))
                return "a \"beach\" with no \"name\"";
            if (definition.Region(beach.region) is not LandRegionDefinition region)
                return $"beach \"{beach.name}\": \"region\" \"{beach.region}\" is no land war region";
            if (!definition.bounds.Contains(beach.lat, beach.lon) || !region.Contains(beach.lat, beach.lon))
                return $"beach \"{beach.name}\" lies outside {region.name}";
            return null;
        }
    }
}
