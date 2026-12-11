using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.AI
{
    // (Rework B3, package B "more varied AI task forces": a light mission preference, templates list their missions
    // and the AI prefers a matching group among the nearest few free ones) Which group the AI sends on a task. Each call site keeps its
    // own rules untouched (which tasks, how many, who may go: free, ready, in reach, strong enough, its kind filters) and its own order
    // (the nearest first, patrol craft first, the strongest first...): its choice is the head of that list. Only among the first few of
    // that list (PreferAmong) that are as good as the head by the call site's own measure (within PreferSlack / PreferSlackNm more
    // distance; where the site orders by something else, an equal on that, Near/Like), a group whose template (campaign.json
    // "groupTemplates" "missions", the one it keeps: GroupTemplates.TemplateOf) lists one of the task's missions goes instead; none does:
    // the head, exactly as before. A group with no template (the player's, a campaign without templates, an older save's group never
    // formed by one, TemplateId null) never suits, so it is never preferred nor passed over for its lack. A light preference only (the
    // campaign AI to be reworked later): no task added, dropped, moved or resized; only who takes it among near-equals.
    //
    // The tasks' missions (tags of GroupTemplateDefinition.MissionTags):
    //   intercepting a surface threat to its bases or a landing force (Defend) .............. strike
    //   escorting a convoy (EscortConvoys) .................................................. escort
    //   escorts called to a landing's port (CallEscort), drawn from the other front (BalanceFronts) escort
    //   raiding an enemy convoy (Raid: the submarines first, then a light surface group) ...... raid
    //   submarine lanes on his supply routes (PatrolLanes) ................................... raid
    //   hunting a submarine or a lead on one (Hunt, HuntLeads) ............................... hunt, asw
    //   a surface or submarine blockade (Blockade) ........................................... blockade
    //   scouting ahead of a landing or force, a feint (SendScout) ............................ scout, patrol
    //   a patrol on the approaches to a port it took (Approaches) ............................ patrol
    //   a sortie patrol off its port (Sorties) ............................................... patrol
    //   a depot's guard, in port or on station (GuardDepots) ................................. coastal
    // Not concerned (no choice among groups): coastal patrols (every idle patrol group takes a box off its base, CoastalPatrols), the
    // campaign.json standing patrols refilled by name (RefillPatrols), a landing's escorts (all the free groups in its port, Invade; a
    // capital group's cover, CoverFor, rework B2).
    internal sealed partial class Commander
    {
        // (Rework B3) The window: the call site's first PreferAmong candidates, those within PreferSlack (25 %) more distance than its
        // choice or PreferSlackNm (30 nm, about an hour and a half at sea) more, whichever is larger: the 30 nm let groups in the same port
        // or a neighbouring anchorage compete when the nearest is next to the target (25 % of 5 nm is nothing), the 25 % keep a group
        // twice as far from ever going first at range. Three: a light hand, the nearest few.
        public const int PreferAmong = 3;
        public const double PreferSlack = 0.25, PreferSlackNm = 30;

        internal static readonly string[] InterceptMissions = { "strike" };
        internal static readonly string[] EscortMissions = { "escort" };
        internal static readonly string[] RaidMissions = { "raid" };
        internal static readonly string[] HuntMissions = { "hunt", "asw" };
        internal static readonly string[] BlockadeMissions = { "blockade" };
        internal static readonly string[] ScoutMissions = { "scout", "patrol" };
        internal static readonly string[] PatrolMissions = { "patrol" };
        internal static readonly string[] GuardMissions = { "coastal" };

        // A group whose template lists one of `missions`: an AI group formed by template (TemplateId) on a templated side, its template
        // the one it keeps, else (its core gone) the one its ships match best now, as KindOf reads it.
        internal static bool Suits(CampaignState state, IUnitCatalog catalog, TaskForce t, IReadOnlyCollection<string> missions) =>
            t.TemplateId != null && GroupTemplates.Templated(state, t.SideId)
            && GroupTemplates.TemplateOf(state, catalog, t) is GroupTemplateDefinition template && template.missions.Any(missions.Contains);

        // (Off: no group ever suits, every call site's choice exactly as before B3. Always on in the game; the tests turn it off to weigh a
        // run with the preference against one without, MissionPreferenceTests.)
        internal bool MissionPreference = true;

        private bool Suits(TaskForce t, IReadOnlyCollection<string> missions) => MissionPreference && Suits(_state, _catalog, t, missions);

        // Within the distance window of the call site's choice (`head`, `nm` its distance to the task).
        internal static Func<TaskForce, TaskForce, bool> Near(Func<TaskForce, double> nm) =>
            (head, other) => nm(other) <= Math.Max(nm(head) * (1 + PreferSlack), nm(head) + PreferSlackNm);

        // The group to send: of the call site's candidates in its order (`ordered`, its choice first), the first of its first
        // PreferAmong that is `like` the head (as good by the site's own measure) and `suits` the task; none: the head. Null: no
        // candidate.
        internal static TaskForce Prefer(IEnumerable<TaskForce> ordered, Func<TaskForce, bool> suits, Func<TaskForce, TaskForce, bool> like)
        {
            List<TaskForce> few = ordered.Take(PreferAmong).ToList();
            if (few.Count == 0)
                return null;
            return few.FirstOrDefault(t => (t == few[0] || like(few[0], t)) && suits(t)) ?? few[0];
        }

        // The same, suiting the task's `missions` (Suits).
        private TaskForce Prefer(IEnumerable<TaskForce> ordered, IReadOnlyCollection<string> missions, Func<TaskForce, TaskForce, bool> like) =>
            Prefer(ordered, t => Suits(t, missions), like);

        // The same by distance alone (the nearest first, `nm` the distance to the task).
        private TaskForce Prefer(IEnumerable<TaskForce> ordered, IReadOnlyCollection<string> missions, Func<TaskForce, double> nm) =>
            Prefer(ordered, missions, Near(nm));

        // A call site that sends several in turn (Sorties, CallEscort, BalanceFronts): its list reordered by Prefer, one at a time (the
        // preferred of what is left, then again), so each it takes is the one Prefer would pick from what remains; with none suiting,
        // its own order unchanged.
        private List<TaskForce> PreferOrder(IEnumerable<TaskForce> ordered, IReadOnlyCollection<string> missions, Func<TaskForce, TaskForce, bool> like) =>
            PreferOrder(ordered, t => Suits(t, missions), like);

        internal static List<TaskForce> PreferOrder(IEnumerable<TaskForce> ordered, Func<TaskForce, bool> suits, Func<TaskForce, TaskForce, bool> like)
        {
            List<TaskForce> left = ordered.ToList(), result = new List<TaskForce>(left.Count);
            // (Each group's suiting asked once: a template's match is worked out from its ships.)
            var suited = new Dictionary<TaskForce, bool>();
            bool Suited(TaskForce t) => suited.TryGetValue(t, out bool s) ? s : suited[t] = suits(t);
            while (left.Count > 0)
            {
                TaskForce next = Prefer(left, Suited, like);
                result.Add(next);
                left.Remove(next);
            }
            return result;
        }
    }
}
