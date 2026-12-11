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
    // ((1.0.5, B5) Empty fields refilled: allied commanders move squadrons to the field that needs them. His side's AI commanders move their squadrons toward the threat by the enemy's own
    // forward-basing rule (CommanderFront.ForwardBase's squadron half, ForwardSquadron, shared through its seam, not copied):
    // - When: every ReorganiseHours (6 h), at the end of his commanders' round (PlayerCommand.Command, after the bases' own air); its clock is the
    //   commanders' memory's Reorganised (the enemy's own field for the same clock, unused on his side before). One squadron a look.
    // - Which: the rule's own: a strike or fighter squadron, rested (Rested) and on no mission, never a patrol squadron, never fighters at a
    //   depot's field, never transports; whose field is farther from the enemy's bases than a third of its aircraft's range; to the nearest field
    //   at least ForwardGainNm (300 nm) nearer them, within that third, with ForwardJetFuelT (100 t) of jet fuel and fewer than FieldCapacity
    //   (48) aircraft, that it reaches in one flight (0.9 of its range); flown there by the rule's own ferry (LaunchFrom, AirMission.Ferry).
    // - Whose (the seam's filters): only a squadron at a base its AI commanders run (CommandTree.Automatic; in Career outside his post) and to
    //   such a base of the same fleet; never his own aircraft away at such a field (Career.Away) nor a carrier's aircraft ashore
    //   (DetachedFromHullId, LeftHullId), never from or to a base he runs himself (inside his post in Career, on direct control in Theatre
    //   Commander).
    // - Left out: the rule's other half (a group's station anchored at a nearer naval base): his side's stations are A2's.
    // - Told: once per move, in the fleet commander's voice, "<fleet> (<who>): <squadron> moves from <field> to <field>.", Routine, no stop; said
    //   inside his post only (CommandTree.Inside, which is everything in Theatre Commander), as the sectors' orders.
    // Tests' switch: AlliedForwardBasing.
    // ((1.0.5, B5) SHIPPED OFF: on the three real maps its one move in the
    // first half hour took a field's only fighters away (NAS Keflavik's 57th FIS to Vágar, Yelizovo's MiG-25PDs to Sokol; Atsugi 4 to 2) and
    // refilled no emptied field, the opposite of its aim (empty fields refilled). The code and its tests stay (they switch it on for
    // themselves).)
    internal sealed partial class Commander
    {
        internal static bool AlliedForwardBasing = false;

        // ((Tests) Its looks so far: one each ReorganiseHours.)
        internal int ForwardLooks;

        private void AlliedForwardBase(SideView view, SideAiState ai, CommandTree tree)
        {
            if (!ForPlayer || !AlliedForwardBasing || ai == null || tree == null || (_state.Now - ai.Reorganised).TotalHours < ReorganiseHours)
                return;
            ai.Reorganised = _state.Now;
            ForwardLooks++;
            List<GeoPoint> his = HisBases(view).Select(At).ToList();
            if (his.Count == 0)
                return;
            // (In Career outside his post, CommandTree.Inside being Career.CommandsBase's test; in Theatre Commander, where every base is his
            // by Career's reading, those on Automatic.)
            bool Runs(string baseId) => tree.NodeOfBase(baseId) is CommandNode n && tree.Automatic(n) && (!tree.HasPost || !tree.Inside(n));
            string FleetOf(string baseId) => tree.FleetOf(tree.NodeOfBase(baseId))?.FleetId;
            var (squadron, from, to) = ForwardSquadron(view, ai, his,
                s => s.AirliftOf == null && s.DetachedFromHullId == 0 && s.LeftHullId == 0 && !Career.Away(_state, s) && Runs(s.BaseId) && FleetOf(s.BaseId) != null,
                (field, b) => Runs(b.id) && FleetOf(b.id) == FleetOf(field.id));
            if (squadron == null || !(tree.FleetOf(tree.NodeOfBase(from.id)) is CommandNode fleet) || !tree.Inside(fleet))
                return;
            _state.Tell(_state.PlayerSideId, $"{fleet.Commander} ({Who(fleet)}): {squadron.Name} moves from {from.name} to {to.name}.", MessageKind.Air, MessageLevel.Routine, At(to))
                .Sent(fleet.Commander);
        }
    }
}
