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
    // (Rework N5b: both sides use them, the AI within its existing base-strike limits) The AI's ship and
    // submarine land attack (Sim/BaseStrikes.Ships.cs). A base strike StrikeBases chose (a field or port it knows of, the enemy's depots, the
    // fields before its landings: from what it knows only) that its aircraft can't fly, being costly there (StrikeCostly) or none in reach,
    // is fired from the sea instead when one of its groups at sea (not a convoy nor a landing group; fired from
    // sea only, both sides) has land-attack missiles in reach of it to spare (BaseStrikes.AiAllowance: an anti-ship-capable missile's only
    // above half the group's full load of it, the rest kept for ships): the group with the most to spare, the nearest of them on a tie, the
    // next if one is refused, firing half of them (BaseStrikes.UsualSalvo), at least SeaStrikeLeast. It counts as one of its
    // base strikes (the day's one, the base's respite), and no other is fired at a base its missiles are still flying at.
    internal sealed partial class Commander
    {
        public const int SeaStrikeLeast = 2;

        // This round's base strikes' rules (from its context; null without them: no sea strike).
        private BaseStrikes _strikes;

        // `field` struck from the sea by one of its groups (see the class): whether it fired.
        private bool SeaStrike(SideView view, BaseDefinition field)
        {
            if (_strikes == null)
                return false;
            GeoPoint at = At(field);
            var candidates = Fleet(view).Where(t => t.Ships.Count > 0 && t.AtSea && !Landing(t))
                .Select(t => (Group: t, Allowed: _strikes.AiAllowance(t, field)))
                .Select(x => (x.Group, x.Allowed, Spare: x.Allowed.Values.Sum(), Nm: GeoPoint.DistanceNm(x.Group.Position, at)))
                .Where(x => x.Spare >= SeaStrikeLeast)
                .OrderByDescending(x => x.Spare).ThenBy(x => x.Nm).ThenBy(x => x.Group.Id).ToList();
            foreach (var x in candidates)
                if (_strikes.Fire(x.Group, field, Math.Min(x.Spare, Math.Max(SeaStrikeLeast, BaseStrikes.UsualSalvo(x.Spare))), out _, x.Allowed) == null)
                    return true;
            return false;
        }

        // ((Rework I3: ship and submarine land-attack missiles can strike rail junctions and depots too) A rail target its
        // aircraft can't reach (Commander.StrikeRail), struck from the sea by the same rules: whether it fired.)
        private bool SeaStrikeRail(SideView view, RailNodeDefinition node)
        {
            if (_strikes == null)
                return false;
            var at = new GeoPoint(node.lat, node.lon);
            var candidates = Fleet(view).Where(t => t.Ships.Count > 0 && t.AtSea && !Landing(t))
                .Select(t => (Group: t, Allowed: _strikes.AiAllowance(t, at)))
                .Select(x => (x.Group, x.Allowed, Spare: x.Allowed.Values.Sum(), Nm: GeoPoint.DistanceNm(x.Group.Position, at)))
                .Where(x => x.Spare >= SeaStrikeLeast)
                .OrderByDescending(x => x.Spare).ThenBy(x => x.Nm).ThenBy(x => x.Group.Id).ToList();
            foreach (var x in candidates)
                if (_strikes.FireRail(x.Group, node.id, Math.Min(x.Spare, Math.Max(SeaStrikeLeast, BaseStrikes.UsualSalvo(x.Spare))), out _, x.Allowed) == null)
                    return true;
            return false;
        }
    }
}
