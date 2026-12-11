using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // The flag a unit flies (0.21: Japanese ships and the Constellation task force once flew wrong flags, an
    // Australian one): its own nation, not its home base's (a JMSDF flotilla at US-run Sasebo, a US carrier group at Darwin).
    internal static class Flags
    {
        // (0.21; (0.25, package I) one rule for the battle's flag and the panel's crew) A ship's flag in a battle: a
        // convoy's merchants under the convoy's, each warship under its own (OfShip).
        public static string InBattle(CampaignState state, IUnitCatalog catalog, TaskForce taskForce, Hull ship) =>
            taskForce.Convoy != null ? taskForce.Nation : OfShip(state, catalog, taskForce.SideId, ship, taskForce.Nation);

        // A ship's: the flag campaign.json gives it (Hull.Nation, Atlantic 1972: a stand-in hull flying its ally's), else its hull's
        // nation in the game (its variant's, else the class's Default), else the campaign catalogue's for the class, else `fallback`;
        // one of its side's nations (CampaignState.NationOf).
        public static string OfShip(CampaignState state, IUnitCatalog catalog, string sideId, Hull hull, string fallback)
        {
            if (!string.IsNullOrEmpty(hull.Nation))
                return state.NationOf(sideId, hull.Nation);
            ShipSpec spec = catalog.Ship(hull.UnitIni);
            string nation = spec.Flags.Where(f => f.Variant == hull.Variant).Select(f => f.Nation).FirstOrDefault()
                            ?? spec.Flags.Where(f => f.Variant == "Default").Select(f => f.Nation).FirstOrDefault()
                            ?? Catalogue(state, sideId, hull.UnitIni)
                            ?? fallback;
            return state.NationOf(sideId, nation);
        }

        // A task force's: the nation most of its ships fly, its first ship's (its flagship's) on a tie; `fallback` with none.
        public static string OfTaskForce(CampaignState state, IUnitCatalog catalog, TaskForce taskForce, string fallback)
        {
            if (taskForce.Ships.Count == 0)
                return fallback;
            var nations = taskForce.Ships.Select(s => OfShip(state, catalog, taskForce.SideId, s, fallback)).ToList();
            return nations.GroupBy(n => n).OrderByDescending(g => g.Count()).ThenBy(g => nations.IndexOf(g.Key)).First().Key;
        }

        // An aircraft type's: the campaign catalogue's, else `fallback` (its base's); one of its side's nations.
        public static string OfAircraft(CampaignState state, string sideId, string unitIni, string fallback) =>
            state.NationOf(sideId, Catalogue(state, sideId, unitIni) ?? fallback);

        // A squadron's: its own (0.25: an allied squadron's, campaign.json force "nation"), else its first aircraft type's.
        public static string OfSquadron(CampaignState state, Squadron squadron) =>
            OfAircraft(state, squadron, squadron.Airframes.FirstOrDefault()?.UnitIni);

        // An aircraft of a squadron's: the squadron's own flag when it is one of its side's nations (0.25), else its type's.
        public static string OfAircraft(CampaignState state, Squadron squadron, string unitIni) =>
            !string.IsNullOrEmpty(squadron.Nation) && state.Definition.Side(squadron.SideId)?.nations.Contains(squadron.Nation) == true
                ? squadron.Nation
                : OfAircraft(state, squadron.SideId, unitIni, state.Base(squadron.BaseId)?.nation);

        // ((Rework Q2.2, the squadron rule: mixed nations share a type's squadron) A flight's of a squadron's aircraft: the flag most of them fly
        // (Airframe.Nation, else the squadron's), the first's on a tie; the squadron's with none.
        public static string OfAirframes(CampaignState state, Squadron squadron, string unitIni, IReadOnlyList<Airframe> airframes)
        {
            string best = null;
            int most = 0;
            for (int i = 0; i < airframes.Count; i++)
            {
                string nation = SquadronRule.NationOf(state, squadron, airframes[i]);
                int n = 0;
                for (int j = 0; j < airframes.Count; j++)
                    if (SquadronRule.NationOf(state, squadron, airframes[j]) == nation)
                        n++;
                if (n > most)
                {
                    most = n;
                    best = nation;
                }
            }
            return best ?? OfAircraft(state, squadron, unitIni);
        }

        // ((Rework Q2.2) The flags a squadron's aircraft fly, the most flown first (one for most squadrons; an allied type's squadron shared by
        // two nations: both).)
        public static List<string> NationsOf(CampaignState state, Squadron squadron) =>
            squadron.Airframes.GroupBy(a => SquadronRule.NationOf(state, squadron, a)).OrderByDescending(g => g.Count()).Select(g => g.Key).ToList();

        // Each task force's flag set from its ships, convoys aside (their merchants sail under their side's flag): a new
        // campaign's, and an older save's (whose groups took their home base's). Once: at every load it would change a flag no ship's loss
        // has changed in the game kept.
        public static void Fix(CampaignState state, IUnitCatalog catalog)
        {
            if (state.FlagsSet)
                return;
            state.FlagsSet = true;
            foreach (TaskForce taskForce in state.TaskForces.Where(t => t.Convoy == null && t.Ships.Count > 0))
                taskForce.Nation = OfTaskForce(state, catalog, taskForce, taskForce.Nation);
        }

        private static string Catalogue(CampaignState state, string sideId, string unitIni) =>
            unitIni == null ? null
                : state.Definition.catalogue?.FirstOrDefault(e => e.unit == unitIni && e.side == sideId && !string.IsNullOrEmpty(e.nation))?.nation;
    }
}
