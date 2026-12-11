using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.AI
{
    // ((Rework F4: decisions only, no combat effects for traits) What the player's commanders' traits change
    // in their decisions (Data/traits.json says each to the player): read by the task force commander (AI/PlayerCommand), the region commander
    // (AI/RegionCommand) and the base and carrier commanders (AI/BaseCommand). A post with no commander (vacant until its replacement is
    // picked) decides as one without traits. The side AI never reads them: the enemy's own named commanders (package O5, Sim/EnemyCommanders)
    // carry traits for the player's dossiers only, with no effect on the side AI until package P. A trait marked "pending" in
    // traits.json has no effect here.
    internal static class CommanderTraits
    {
        public const double AggressiveOdds = 0.1, RecklessOdds = 0.2, LoneWolfOdds = 0.1;
        public const double CravenRetreat = 1.25, LineageRetreat = 0.75;
        public const double MissileReachNm = 50, LoneWolfNm = 100, OpportunistNm = 150, OpportunistShare = 0.5, ConcealNm = 100, CausticNm = 100;
        public const double LogisticianLevel = 0.5, CautiousDamage = 0.15, PoorPlannerFuel = 0.2;
        public const double MethodicalFixHours = 1, HesitantHours = 1, NightWeight = 1.5, GloryWeight = 2, TorpedoWeight = 1.5, SilentReach = 1.5;
        public const double AviationRaid = 1.5, FighterDirectorNm = 50, SearchExpertHours = 8;
        public const int WeatherSeaState = 6;
        // (Night fighter: night between dusk and dawn by the sun's local time at the place: NightFrom to NightTo, hours.)
        public const double NightFrom = 19, NightTo = 6;

        // Whether a node's commander has a trait in effect.
        public static bool Has(CampaignState state, CommandNode node, string trait) =>
            Commanders.PersonOf(state, node) is CommanderPerson person && person.Has(trait) && Commanders.Book(state).Trait(trait)?.InEffect != false;

        // ("aggressive", "cautious") The stance it fights by: one step bolder or more careful than set.
        public static Stance StanceOf(CampaignState state, CommandNode node)
        {
            Stance set = node?.Steering?.Stance ?? Stance.Hold;
            if (Has(state, node, "aggressive"))
                return set == Stance.Defend ? Stance.Hold : Stance.Attack;
            if (Has(state, node, "cautious"))
                return set == Stance.Attack ? Stance.Hold : Stance.Defend;
            return set;
        }

        // ("aggressive", "reckless", "lone_wolf") The odds it takes an enemy on at: its stance's, made worse; ((1.0.1 package 5, item 20: count
        // what joins, never below even) never under even (CommandRules.EvenOdds; LeastOdds, 0.1, before): a trait may raise
        // the bar, never lower it below 1.)
        public static double OddsOf(CampaignState state, CommandNode node, bool alone = false)
        {
            bool old = state?.OldCommandOdds == true;
            double odds = old ? CommandRules.RawOdds(StanceOf(state, node)) : CommandRules.Odds(StanceOf(state, node));
            if (Has(state, node, "aggressive"))
                odds -= AggressiveOdds;
            if (Has(state, node, "reckless"))
                odds -= RecklessOdds;
            if (alone && Has(state, node, "lone_wolf"))
                odds -= LoneWolfOdds;
            return Math.Max(Least(state), odds);
        }

        // (The least odds: even; a test world of the older rules (CampaignState.OldCommandOdds) LeastOdds.)
        public const double LeastOdds = 0.1;

        private static double Least(CampaignState state) => state?.OldCommandOdds == true ? LeastOdds : CommandRules.EvenOdds;

        public static bool Accepts(CampaignState state, CommandNode node, double own, double enemy, bool alone = false) => own >= enemy * OddsOf(state, node, alone);

        // ("craven", "naval_lineage") Whether a chase goes on: its odds, a Craven commander's a quarter better, one of naval lineage's a quarter
        // worse, before it breaks off as outmatched. ((1.0.1 package 5, item 20) Never below even, naval lineage or not.)
        public static bool HoldsOn(CampaignState state, CommandNode node, double own, double enemy, bool alone = false)
        {
            double factor = Has(state, node, "craven") ? CravenRetreat : Has(state, node, "naval_lineage") ? LineageRetreat : 1;
            return own >= enemy * Math.Max(Least(state), OddsOf(state, node, alone) * factor);
        }

        // ("missile_adherent") How far it reacts: its stance's reach, 50 nm more for a missile adherent.
        public static double ReachNm(CampaignState state, CommandNode node) =>
            CommandRules.ReachNm(StanceOf(state, node)) + (Has(state, node, "missile_adherent") ? MissileReachNm : 0);

        // ("old_guard") How far past its border it pursues.
        public static double PursuitNm(CampaignState state, CommandNode node) => Has(state, node, "old_guard") ? 0 : CommandRules.PursuitNm;

        // ("logistician", "cautious", "poor_planner") When it goes to port: fuel, weapons and damage thresholds.
        public static (double Fuel, double Weapons, double Damage) PortLevels(CampaignState state, CommandNode node)
        {
            double fuel = AiTask.PortFuel, weapons = AiTask.PortWeapons, damage = AiTask.PortDamage;
            if (Has(state, node, "logistician"))
            {
                fuel = Math.Max(fuel, LogisticianLevel);
                weapons = Math.Max(weapons, LogisticianLevel);
            }
            if (Has(state, node, "poor_planner"))
                fuel = Math.Min(fuel, PoorPlannerFuel);
            if (Has(state, node, "cautious"))
                damage = Math.Min(damage, CautiousDamage);
            return (fuel, weapons, damage);
        }

        public static string NeedsPort(AiContext context, CommandNode node, TaskForce group)
        {
            var (fuel, weapons, damage) = PortLevels(context.State, node);
            return AiTask.NeedsPort(context.State, context.Catalog, group, fuel, weapons, damage);
        }

        // ("convoy_man") Its priorities with convoys and lanes one place higher.
        public static List<CommandPriority> Ranked(CampaignState state, CommandNode node, List<CommandPriority> ranked)
        {
            if (ranked == null || !Has(state, node, "convoy_man"))
                return ranked;
            var list = ranked.ToList();
            int at = list.IndexOf(CommandPriority.Lanes);
            if (at > 0)
            {
                list.RemoveAt(at);
                list.Insert(at - 1, CommandPriority.Lanes);
            }
            return list;
        }

        // ("cool_head", "methodical", "hesitant") Whether it may go for a known enemy at all: identified (a cool head never chases a decoy or a
        // feint), with a fix within the hour (methodical), known for an hour (hesitant: KnownSince, kept on its node).
        public static bool MayChase(CampaignState state, CommandNode node, KnownEnemy enemy)
        {
            if (Has(state, node, "cool_head") && !enemy.Identified)
                return false;
            if (Has(state, node, "methodical") && (state.Now - enemy.Seen).TotalHours > MethodicalFixHours)
                return false;
            if (Has(state, node, "hesitant"))
            {
                if (!node.KnownSince.TryGetValue(enemy.MoverId, out DateTime since))
                    node.KnownSince[enemy.MoverId] = since = state.Now;
                if ((state.Now - since).TotalHours < HesitantHours)
                    return false;
            }
            return true;
        }

        // (Hesitant's memory kept small: groups no longer known forgotten.)
        public static void Forget(CommandNode node, IEnumerable<KnownEnemy> known)
        {
            if (node.KnownSince.Count == 0)
                return;
            var ids = new HashSet<int>(known.Select(e => e.MoverId));
            foreach (int gone in node.KnownSince.Keys.Where(id => !ids.Contains(id)).ToList())
                node.KnownSince.Remove(gone);
        }

        // ("night_fighter", "glory_seeker", "torpedo_expert") How much more a target weighs: at night, with a capital ship known in it, a submarine.
        public static double TargetWeight(CampaignState state, IUnitCatalog catalog, CommandNode node, KnownEnemy enemy, CommandPriority category)
        {
            double weight = 1;
            if (Has(state, node, "night_fighter") && Night(state.Now, enemy.Position))
                weight *= NightWeight;
            if (Has(state, node, "glory_seeker") && enemy.Identified && state.TaskForces.FirstOrDefault(t => t.Id == enemy.MoverId) is TaskForce known
                && known.Ships.Any(s => Commanders.Capital(catalog, s)))
                weight *= GloryWeight;
            if (category == CommandPriority.Submarines && Has(state, node, "torpedo_expert"))
                weight *= TorpedoWeight;
            return weight;
        }

        // Night at a place: the sun's local time (by its longitude) between NightFrom and NightTo.
        public static bool Night(DateTime utc, GeoPoint at)
        {
            double local = ((utc.Hour + utc.Minute / 60.0 + at.Lon / 15) % 24 + 24) % 24;
            return local >= NightFrom || local < NightTo;
        }

        // ("silent_hunter") A submarine group's reach for convoys and lanes.
        public static double LaneReach(CampaignState state, CommandNode node, bool submarines, double reach) =>
            submarines && Has(state, node, "silent_hunter") ? reach * SilentReach : reach;

        // ("opportunist") A weak target (OpportunistShare of its strength or less) within OpportunistNm: pursued past its border.
        public static bool Opportune(CampaignState state, CommandNode node, double own, double enemy, double nm) =>
            Has(state, node, "opportunist") && nm <= OpportunistNm && enemy <= own * OpportunistShare;

        // --- The base and carrier commanders' (AI/BaseCommand) ---

        // ("missile_adherent", "flight_deck_manager") The CAP pairs it keeps: one fewer (never none when there were any), one more.
        public static int CapPairs(CampaignState state, CommandNode node, int pairs, int fighters)
        {
            if (Has(state, node, "missile_adherent") && pairs > 1)
                pairs--;
            if (Has(state, node, "flight_deck_manager") && pairs > 0 && fighters / Commander.FightersPerPair > pairs)
                pairs++;
            return pairs;
        }

        // ("aviation_enthusiast") A raid's size: half as large again.
        public static int RaidSize(CampaignState state, CommandNode node, int size) =>
            Has(state, node, "aviation_enthusiast") ? (int)Math.Ceiling(size * AviationRaid) : size;

        // ("ground_pounder") Whether it flies its own daily strike at the rail (Commander.GroundPounders): the trait, and not on Defend. (The stance the player set, as the card says, not StanceOf's: a cautious
        // commander on Hold still flies, an aggressive one on Defend doesn't.)
        public static bool PoundsTheRail(CampaignState state, CommandNode node) => Has(state, node, "ground_pounder") && (node?.Steering?.Stance ?? Stance.Hold) != Stance.Defend;

        // ("fighter_director") How much farther out it intercepts.
        public static double InterceptExtraNm(CampaignState state, CommandNode node) => Has(state, node, "fighter_director") ? FighterDirectorNm : 0;

        // ("search_pattern_expert") How often it searches and reconnoitres.
        public static double LookHours(CampaignState state, CommandNode node, double hours) => Has(state, node, "search_pattern_expert") ? Math.Min(hours, SearchExpertHours) : hours;

        // ("weather_wise") Whether it plans no air missions now: sea state WeatherSeaState or more where its aircraft fly from (its CAP and
        // interceptions still fly: the conservative reading, a base isn't left bare).
        public static bool Grounded(CampaignState state, CommandNode node, Func<GeoPoint, DateTime, Sim.WeatherSample> weather, GeoPoint at) =>
            weather != null && Has(state, node, "weather_wise") && weather(at, state.Now).SeaState >= WeatherSeaState;
    }
}
