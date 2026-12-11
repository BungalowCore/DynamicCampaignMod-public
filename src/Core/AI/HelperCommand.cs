using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.AI
{
    // ((Rework G9-6: cover is asked of a superior, who sends a captain to help) Who his superior can
    // send (Sim/AdmiraltyGroupHelp asks): the nearest group under his direct superior, outside his post, its commander a Captain: never a carrier group, a landing group or a flag
    // officer's force, nor anything that isn't a warship group; free by the test the sectors give work by (a group on a patrol only with none free, as CommandRegion takes one),
    // and able to be with him inside the time it is lent for. The order is the sector's ordinary kind (Hand): a real Follow through Missions, so a chase ends in it again (Retake).
    internal sealed partial class Commander
    {
        // Under a task force's or task group's superior: its sector's; a sector's: its fleet's other sectors; a fleet's: the other fleets' (the theatre's).
        private static IEnumerable<CommandNode> SectorsAskable(CommandTree tree, CommandNode post) => post?.Level switch
        {
            CommandLevel.TaskForce or CommandLevel.TaskGroup => tree.SectorOf(post) is CommandNode sector ? new[] { sector } : tree.SectorsOf(tree.FleetOf(post)),
            CommandLevel.Sector => tree.SectorsOf(tree.FleetOf(post)).Where(s => s != post),
            CommandLevel.Fleet => tree.Fleets.Where(f => f != post).SelectMany(tree.SectorsOf),
            _ => Enumerable.Empty<CommandNode>(),
        };

        internal TaskForce FindHelper(SideView view, SideAiState ai, AiContext context, CommandTree tree, TaskForce his)
        {
            CommandNode post = tree.PlayerNode;
            double Nm(TaskForce t) => GeoPoint.DistanceNm(t.Position, his.Position);
            bool Fit((CommandNode Node, TaskForce Group) x) =>
                x.Group != his && !tree.HisPostsOwn(x.Node) && Combatant(x.Group) && !Commanders.CarrierGroup(_state, x.Group)
                && Commanders.PersonOf(_state, x.Node)?.RankKey == CommanderBook.Captain
                && Nm(x.Group) * ReachMargin <= Logistics.SpeedOf(x.Group, _catalog) * Admiralty.GroupHelpHours && CanReach(view, x.Group, his.Position);
            var free = new List<(CommandNode Node, TaskForce Group)>();
            var patrols = new List<(CommandNode Node, TaskForce Group)>();
            foreach (CommandNode sector in SectorsAskable(tree, post).Where(tree.Automatic))
                foreach ((CommandNode Node, TaskForce Group) x in Run(tree, sector))
                {
                    if (Available(context, ai, x.Node, x.Group))
                        free.Add(x);
                    else if (x.Node.TaskedBy == sector.Id && x.Node.Job?.StartsWith("patrol:") == true && ai.TaskOf(x.Group.Id) == null)
                        patrols.Add(x);
                }
            TaskForce Nearest(List<(CommandNode Node, TaskForce Group)> among) => among.Where(Fit).OrderBy(x => Nm(x.Group)).ThenBy(x => x.Group.Id).Select(x => x.Group).FirstOrDefault();
            return Nearest(free) ?? Nearest(patrols);
        }

        // The order, by `helper`'s sector, under `key`: false when it can't take it up now.
        internal bool SendHelper(AiContext context, CommandTree tree, TaskForce helper, TaskForce his, string key, string what)
        {
            CommandNode node = tree.NodeOf(helper.Id);
            CommandNode sector = tree.SectorOf(node);
            return node != null && sector != null
                   && Hand(context, tree, sector, node, helper, new GroupMission { Kind = MissionKind.Follow, TargetId = his.Id, Point = his.Position }, key, what);
        }

        // (For a Captain the ship is added to his task force, so that he doesn't get two.) A ship delivered for a Captain, sailing to
        // join his task force (Sim/AdmiraltyRequests.Reinforcements): `work` given by her sector as SendHelper's Follow is; false when it can't
        // be taken up now.
        internal bool SendToJoin(AiContext context, CommandTree tree, TaskForce group, GroupMission work, string key, string what)
        {
            CommandNode node = tree.NodeOf(group.Id);
            CommandNode sector = tree.SectorOf(node);
            return node != null && sector != null && Hand(context, tree, sector, node, group, work, key, what);
        }
    }
}
