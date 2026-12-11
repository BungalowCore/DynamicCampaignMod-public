using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.AI
{
    // (Rework P8, package C: in every campaign an enemy carrier within reach sends raids at his task forces and bases like an enemy airfield
    // does, inside the same daily raid limits; (B1) she sends her own search aircraft first as the raid's spotter, which can be shot down;
    // strikes only, no patrols on the map)
    // The game master's carriers as raid sources for Commander.Launch:
    // - only where no field's squadron can fly it (Launch's own pick first): a carrier widens where a raid can come from and adds no raid to
    //   the day. Every raid still passes StrikeAt's or StrikeBases' limits before it gets here (DayAllows, CountStrike, the counter raids'
    //   Rhythm.CounterRaidAllowed, the 24 h per target, the 4 h gap, a timed attack's raid as the attack rules have it), so it is counted as a field's;
    // - only a raid (AirMission.Strike at a group, StrikeBase at a base) or its spotter (AirMission.Spot): never a search, patrol, cover,
    //   interception or escort (the escort comes from fields only, as StrikeAt asks for it with AirSuperiority);
    // - from a carrier of a side the game master runs for after its takeover (Rhythm.RunsFor: never the player's commanders, never the allied
    //   AI, never a side held or not yet taken over), at sea (CarrierAir.LaunchRefused), her deck open now (WeatherEffects.DeckClosed: a typhoon
    //   or sea state 8+, as his; the weather's own wait at take-off, AirOperations.LaunchRefused, stays behind it), not withdrawing from a
    //   contact (Battles.Withdraw's Disengagement), nearest the point first;
    // - armed off her deck as the player's carrier commanders arm theirs (BaseCommand.FlyDeck: her wing's launchable fixed-wing types, a
    //   loadout for the role her magazine holds the stores of, the point within a third of its range off her deck, the deck cycle, her
    //   magazine, never a tanker); the flight is hers (AiTask's deck branch: CarrierAir.Prepare, home on her as she sails, its losses off her
    //   wing, lost with her);
    // - the spotter: a recon loadout or a maritime patrol type of her wing (an S-3A), else her early-warning aircraft (an E-2C); none (a Kiev's
    //   Yak-38s), no spotter from her and no raid until something else of the side holds him.
    internal sealed partial class Commander
    {
        // ((Rework P8, C4) The long run's switch for its "without carriers" count; the game's own value is always true.)
        internal static bool DeckRaids = true;

        // ((Set at each plan round: CampaignAI's weather rules, for her deck's closure.))
        private WeatherEffects _deckWeather;

        // The game master's carriers that may launch a raid now (see the class's comment), each with her group.
        internal static IEnumerable<(TaskForce Group, Hull Hull)> RaidDecks(CampaignState state, IUnitCatalog catalog, CarrierAir deck, WeatherEffects weather, string sideId)
        {
            if (!DeckRaids || deck == null || sideId == null || !Rhythm.RunsFor(state, sideId))
                yield break;
            foreach (TaskForce group in state.TaskForces)
            {
                if (group.SideId != sideId || !group.AtSea || group.Ships.Count == 0 || weather?.DeckClosed(group) == true || Withdrawing(state, group))
                    continue;
                foreach (Hull hull in group.Ships)
                    if (CarrierAir.IsCarrier(catalog, catalog.Ship(hull.UnitIni), hull) && deck.LaunchRefused(hull) == null)
                        yield return (group, hull);
            }
        }

        private static bool Withdrawing(CampaignState state, TaskForce group)
        {
            foreach (Disengagement d in state.Disengaged)
                if (d.WithdrawingId == group.Id)
                    return true;
            return false;
        }

        // Launch's carrier branch (no squadron could fly it): a raid or its spotter off the nearest of the game master's carriers that can.
        private bool DeckLaunch(SideAiState ai, AirRole role, GeoPoint point, int count, AirMission mission, int targetId, Func<LoadoutSpec, bool> fits, string baseId, int least,
                                Func<GeoPoint, LoadoutSpec, GeoPoint> launchFrom, bool probe)
        {
            if (ForPlayer || !(mission is AirMission.Strike or AirMission.StrikeBase or AirMission.Spot))
                return false;
            foreach (var (group, hull) in RaidDecks(_state, _catalog, _deck, _deckWeather, ai.SideId)
                         .OrderBy(d => GeoPoint.DistanceNm(d.Group.Position, point)).ThenBy(d => d.Hull.Id).ToList())
            {
                var source = new AirSource { Hull = hull, Group = group, At = group.Position, Name = hull.Name };
                if (FlyDeck(ai, source, role, point, count, mission, targetId, false, fits, baseId, least, launchFrom, probe))
                    return true;
                // (B1: "her own search aircraft", the type her wing has for it: an early-warning aircraft when she has no recon or patrol type.)
                if (mission == AirMission.Spot
                    && FlyDeck(ai, source, AirRole.Support, point, 1, mission, targetId, false, l => l.Name.StartsWith("AEW", StringComparison.OrdinalIgnoreCase), baseId, 0, null, probe))
                    return true;
            }
            return false;
        }
    }
}
