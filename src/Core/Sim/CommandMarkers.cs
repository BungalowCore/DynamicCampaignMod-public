using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // ((Rework F5: map markers on every unit: the commander's initials on a chevron, filled navy blue
    // when the commander runs it, outlined grey under direct control, fading far out, a map-filter toggle) What UI/Map/CommandMarkerLayer
    // draws, worked out here (pure, tested): one marker per task force of the player's side (not convoys: no commander) and per base he holds,
    // at its place, and its style by who runs it.
    // ((Rework M1f-3) No initials any more: the flag of the commander's rank in his navy's
    // pattern (CommandFlags: a captain's commissioning pennant, the one-star's broad pennant, star flags above); a vacant post flies its post's
    // rank's; no flag under direct control. In Career the units of the player's command are ringed orange, and the one carrying his own flag (his
    // post's task force, else his flagship's group) flies his rank's flag in orange.)
    internal static class CommandMarkers
    {
        // (Pixels a degree: whole from FullPpd, gone at GonePpd: one zoom step further in than the 10 and 5 before.)
        public const double FullPpd = 20, GonePpd = 10;

        internal enum Style
        {
            // Run by its commander: the chevron filled navy blue.
            Commander,
            // Under the player's direct control: outlined grey.
            Direct,
        }

        internal sealed class Marker
        {
            // "tf:12", "base:yokosuka": what the layer keeps its element by.
            public string Key;
            public int NodeId, MoverId;
            // ((Rework Q4.5) A group in port, a base: where its flag stands alone, beside the icon (no name in the game); else null.)
            public string PortId;
            public bool Base;
            public GeoPoint At;
            public Style Style;
            // ((Rework M1f-3) Its flag (none under direct control, unless it is the player's own), its navy's pattern, the player's own flag,
            // the orange ring of his command.)
            public bool Flag;
            public CommandFlags.Kind Kind;
            public int Stars;
            public CommandFlags.Pattern Pattern;
            public bool Player, Ringed;

            // What is drawn, for the layer to repaint only on change.
            public string Look => Flag ? $"{Kind}|{Stars}|{Pattern}|{Player}|{Ringed}" : $"none|{Ringed}";
        }

        public static List<Marker> Of(CampaignState state)
        {
            var markers = new List<Marker>();
            CommandTree tree = state?.Command;
            if (tree == null || state.PlayerSideId == null)
                return markers;
            // ((Rework M1f-3) The player's command and his flag, Career only.)
            bool career = Career.On(state) && tree.HasPost;
            CommandNode post = career ? tree.PlayerNode : null;
            int flagGroup = !career ? 0 : post?.Level == CommandLevel.TaskForce ? post.MoverId : Promotions.FlagshipGroupId(state);
            var (playerKind, playerStars) = career ? CommandFlags.OfRankIndex(PlayerCommander.RankIndex(state)) : (CommandFlags.Kind.Pennant, 0);
            CommandFlags.Pattern playerPattern = CommandFlags.PatternOf(career ? PlayerCommander.NavyOf(state, PlayerCommander.Of(state))?.id : null);
            Marker Make(CommandNode node, string key, GeoPoint at, bool isBase, int moverId, string portId)
            {
                bool automatic = tree.Automatic(node);
                var marker = new Marker
                {
                    Key = key, NodeId = node.Id, MoverId = moverId, PortId = portId, Base = isBase, At = at, Style = automatic ? Style.Commander : Style.Direct,
                    Ringed = career && tree.Inside(node),
                };
                if (career && moverId != 0 && moverId == flagGroup)
                {
                    marker.Flag = marker.Player = true;
                    marker.Kind = playerKind;
                    marker.Stars = playerStars;
                    marker.Pattern = playerPattern;
                }
                else if (automatic)
                {
                    CommanderPerson person = Commanders.PersonOf(state, node);
                    (marker.Kind, marker.Stars) = CommandFlags.OfRank(person?.RankKey ?? Commanders.RankKeyOf(state, node));
                    marker.Pattern = CommandFlags.PatternOf(person != null ? Commanders.NavyOf(state, person).id : Commanders.NavyFor(state, node)?.id);
                    marker.Flag = true;
                }
                return marker;
            }
            foreach (TaskForce group in state.TaskForces)
                if (group.SideId == state.PlayerSideId && group.Convoy == null && tree.NodeOf(group.Id) is CommandNode node)
                    markers.Add(Make(node, "tf:" + group.Id, group.Position, false, group.Id, group.PortId));
            foreach (CommandNode node in tree.Nodes.Where(n => n.Level == CommandLevel.Base && !n.Lost))
                if (state.Base(node.BaseId) is BaseDefinition b && state.IsPlayerSide(state.OwnerOf(b.id)))
                    markers.Add(Make(node, "base:" + b.id, state.Position(b), true, 0, b.id));
            return markers;
        }

        // Its opacity at `ppd` pixels a degree: 1 from FullPpd, 0 at GonePpd and below, in MapLabelFade's steps between.
        public static double Opacity(double ppd) =>
            double.IsNaN(ppd) || ppd >= FullPpd ? 1 : ppd <= GonePpd ? 0 : System.Math.Round((ppd - GonePpd) / (FullPpd - GonePpd) / MapLabelFade.Step) * MapLabelFade.Step;
    }
}
