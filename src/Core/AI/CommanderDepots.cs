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
    // (Rework N5: the AI uses it against the player too, its bombers going for the player's depots, and defends its own depots once they are
    // hit) The AI and the supply depots struck from the air (Sim/Lanes/DepotStrikes):
    // - its strikes on bases (StrikeBases) take the enemy's depots too, the most important first (EnemyDepots: the most lanes fed; depots and
    //   lanes are known to both sides, his output isn't), taking turns with his fields and ports, within the base strikes' limits;
    // - a depot of its own attacked within DepotStrikes.DefendHours (3 days; any attack: one shot down to the last
    //   or too light to count too) keeps a fighter pair on patrol over it (DefendDepots: a CAP, as its standing patrols are flown, relieved as
    //   one turns home), MaxDepotCaps depots at once, the latest attacked first; its guard group (GuardDepots) and its SAM sites stand as before.
    internal sealed partial class Commander
    {
        public const int MaxDepotCaps = 2, DepotCapFighters = 2;
        // A CAP within this of a depot is its patrol.
        public const double DepotCapNm = 30;

        // The enemy's supply depots, the most important first: the most lanes fed (his lanes both sides see; not his output, which
        // the fog hides), then by id.
        internal List<BaseDefinition> EnemyDepots(SideView view) =>
            _state.Definition.bases.Where(b => _state.OwnerOf(b.id) is string owner && owner != view.SideId && _state.IsDepot(b))
                .OrderByDescending(b => _seaLanes?.Network.Lanes.Count(l => l.FromId == b.id) ?? 0)
                .ThenBy(b => b.id, StringComparer.Ordinal).ToList();

        // Its own depots attacked lately each kept a fighter patrol over them (see the class).
        private void DefendDepots(SideView view, SideAiState ai)
        {
            List<BaseDefinition> struck = view.Bases.Where(b => _state.IsDepot(b) && DepotStrikes.StruckLately(_state, b.id))
                .OrderByDescending(b => DepotStrikes.DamageOf(_state, b.id).LastHit).ThenBy(b => b.id, StringComparer.Ordinal).Take(MaxDepotCaps).ToList();
            foreach (BaseDefinition depot in struck)
            {
                GeoPoint at = At(depot);
                bool covered = ai.Tasks.OfType<AirMissionTask>().Any(t => t.Mission == AirMission.Cap && GeoPoint.DistanceNm(t.Point, at) <= DepotCapNm
                                                                          && (t.MoverId == 0 || _state.Flights.FirstOrDefault(f => f.Id == t.MoverId) is Flight f && !f.Returning));
                if (covered || Costly(ai, at))
                    continue;
                Launch(view, ai, AirRole.AirSuperiority, at, DepotCapFighters, AirMission.Cap, 0);
            }
        }
    }
}
