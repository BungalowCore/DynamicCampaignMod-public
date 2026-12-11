using System;
using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // What the "Ask for a group" button can be for one of his groups: not his to ask; free to ask; a group following this one; following another of his; nobody to send; the wait after the last.
    internal enum GroupAsk
    {
        NotOffered,
        Available,
        Running,
        Elsewhere,
        NoFreeGroup,
        Waiting,
    }

    // ((Rework G9-6: cover is asked only of a superior, who
    // sends a captain to help) In Career, any post with a superior, for a group of his at sea: he asks his direct superior, free and answered at once, in his superior's voice (about 1
    // time in 4 he says no, by character). A yes orders one task force led by a Captain (AI/HelperCommand: who) to follow him for GroupHelpHours; his reply names that Captain and group.
    // One at a time; it ends early if his group goes into port or is sunk, then goes back to its sector's work; none again for GroupHelpWaitHours after it ends.
    internal sealed partial class Admiralty
    {
        public const double GroupHelpHours = 24, GroupHelpWaitHours = 48;
        // ((Review COMMAND-7) A no sets a wait too, so that a refusal can't be asked away the next hour; 12 h.)
        public const double GroupRefusedWaitHours = 12;
        public const string HelpJob = "help:";
        // ((About 1 in 4, by character) The sharp and the careful a little more often, the bold rarely.)
        public const double GroupRefuseSharp = 0.33, GroupRefuseCareful = 0.3, GroupRefuseBold = 0.15, GroupRefusePlain = 0.25;

        // Set by CampaignSim: the group that would be sent to one of his, and sending it (AI/CampaignAI).
        public Func<TaskForce, TaskForce> FindHelper;
        public Func<TaskForce, TaskForce, string, string, bool> SendHelper;
        // (For tests: the superior's refusal forced on or off.)
        internal double? GroupRefuseOdds { get; set; }

        // The button's state, all but whether anyone is free (HasFreeGroup is the costly look: the button looks on a slow clock, the ask at once).
        public GroupAsk GroupAskOf(TaskForce group)
        {
            CommandTree tree = _state.Command;
            if (!InCareer || !AsksAt(CareerPost)
                || group == null || group.Convoy != null || !group.AtSea || !_state.IsPlayerSide(group.SideId) || !Career.Commands(_state, group))
                return GroupAsk.NotOffered;
            if (tree.Help is GroupHelp help)
                return help.ForId == group.Id ? GroupAsk.Running : GroupAsk.Elsewhere;
            return _state.Now < tree.NoHelpBefore ? GroupAsk.Waiting : GroupAsk.Available;
        }

        // ((G9-6; P9: shared with AI/AlliedWar.HelpLook, so that help never comes unasked where he could not ask) The
        // posts he may ask his superior for a group from: any post but the Theatre (no superior) and an air base's.
        internal static bool AsksAt(CommandNode post) => post != null && !(post.Level is CommandLevel.Theatre or CommandLevel.Base);

        public bool HasFreeGroup(TaskForce group) => FindHelper?.Invoke(group) != null;

        // Whose groups he can be sent: "in your sector"; a higher post's its own.
        public string GroupAskPlace() => CareerPost?.Level switch
        {
            CommandLevel.Sector => "in the other sectors of your fleet",
            CommandLevel.Fleet => "in the other fleets",
            _ => "in your sector",
        };

        // The button's tip: "your sector's nearest free group".
        public string GroupAskSource() => CareerPost?.Level switch
        {
            CommandLevel.Sector => "the nearest free group of another sector of your fleet",
            CommandLevel.Fleet => "the nearest free group of another fleet",
            _ => "your sector's nearest free group",
        };

        // The group following this one; null: none.
        public TaskForce HelperOf(TaskForce group) =>
            _state.Command?.Help is GroupHelp help && help.ForId == group?.Id ? _state.TaskForces.FirstOrDefault(t => t.Id == help.HelperId) : null;

        // ((The map shows it following) The helper and him, for the dashed line on the map (UI/Map/GroupHelpLine); null: no group following.)
        public (GeoPoint From, GeoPoint To)? HelpLine() => _state.Command?.Help == null ? ((GeoPoint, GeoPoint)?)null : HelpEnds(_state.Command.Help);

        private (GeoPoint From, GeoPoint To)? HelpEnds(GroupHelp help)
        {
            TaskForce helper = _state.TaskForces.FirstOrDefault(t => t.Id == help.HelperId), his = _state.TaskForces.FirstOrDefault(t => t.Id == help.ForId);
            return helper == null || his == null ? ((GeoPoint, GeoPoint)?)null : (helper.Position, his.Position);
        }

        public RequestResult AskForGroup(TaskForce group)
        {
            GroupAsk now = GroupAskOf(group);
            if (now != GroupAsk.Available)
                return new RequestResult { Answer = RequestAnswer.Refused, Refused = now == GroupAsk.NotOffered ? "Not a group of yours." : "Not now." };
            string none = $"No free group {GroupAskPlace()}.";
            TaskForce helper = FindHelper?.Invoke(group);
            if (helper == null)
                return new RequestResult { Answer = RequestAnswer.Refused, Refused = none };
            CommandTree tree = _state.Command;
            string side = _state.PlayerSideId, temper = Temper(), rank = PlayerCommander.RankName(_state);
            rank = rank.Contains("Admiral") ? "Admiral" : rank;
            int seed = Story.Hash($"{group.Id}:{_state.Now:yyyyMMddHH}");
            var voice = new Voice("askgroup", seed);
            string reply;
            if (new Random(Story.Mix(seed)).NextDouble() < (GroupRefuseOdds ?? RefuseChance(temper)))
            {
                reply = temper switch
                {
                    "sharp" => voice.Pick("no", $"Every hull I have is spoken for, {rank}. Sink something first, and then ask me again.", "You have ships. Use them."),
                    "bold" => voice.Pick("no", $"I won't pull a ship off the line for you, {rank}. You have enough to start with.", "Not today. Press on with what you have."),
                    "careful" => voice.Pick("no", $"I can't spare a group just now, {rank}. Stay where I can reach you.", "Not yet. I want every group where it is for the moment."),
                    "staff" => voice.Pick("no", "Request denied: no group can be released at this time.", "Denied: all groups are committed."),
                    _ => voice.Pick("no", "I can't spare a group just now.", $"Nothing I can send you at present, {rank}."),
                };
                // (Asked again within the hour he says the same: in Messages once.)
                if (tree.HelpRefusalTold != seed)
                {
                    tree.HelpRefusalTold = seed;
                    _state.Tell(side, $"{Career.SuperiorName(_state)}: {reply}", MessageKind.Admiralty, MessageLevel.Routine);
                }
                tree.NoHelpBefore = _state.Now.AddHours(GroupRefusedWaitHours);
                return new RequestResult { Answer = RequestAnswer.Refused, Reply = reply };
            }
            DateTime until = _state.Now.AddHours(GroupHelpHours);
            string by = TimeText.At(until, _state.Now);
            if (SendHelper?.Invoke(helper, group, $"{HelpJob}{group.Id}", $"follow {group.Name} until {by}") != true)
                return new RequestResult { Answer = RequestAnswer.Refused, Refused = none };
            tree.Help = new GroupHelp { HelperId = helper.Id, ForId = group.Id, Until = until };
            string captain = Commanders.Title(_state, Commanders.PersonOf(_state, tree.NodeOf(helper.Id))), name = helper.Name;
            reply = temper switch
            {
                "sharp" => voice.Pick("yes", $"{captain} in {name} will follow you until {by}. Don't lose them.", $"You can have {captain} and {name} until {by}. Then they come back to me."),
                "bold" => voice.Pick("yes", $"{captain} and {name} are on their way to you, until {by}. Use them.", $"I'm sending you {captain} with {name}, until {by}. Go and hit something."),
                "careful" => voice.Pick("yes", $"{captain} will bring {name} to you and stay until {by}. Look after them.", $"{name}, under {captain}, is yours until {by}. I want it back whole."),
                "staff" => voice.Pick("yes", $"Approved: {name}, {captain}, ordered to follow you until {by}.", $"{captain} and {name} are assigned to follow you until {by}."),
                _ => voice.Pick("yes", $"{captain} and {name} will follow you until {by}.", $"I've ordered {captain} to follow you with {name} until {by}."),
            };
            _state.Tell(side, $"{Career.SuperiorName(_state)}: {reply}", MessageKind.Admiralty, MessageLevel.Routine);
            return new RequestResult { Answer = RequestAnswer.Approved, Reply = reply };
        }

        // ((Rework P9, G4: sometimes, as the story needs) Help he did not ask for, his superior sending it as he is clearly
        // outmatched (AI/AlliedWar.HelpLook): the same helper and order as an ask's yes (FindHelper, SendHelper, GroupHelpHours), marked Unasked,
        // told in his superior's voice with only those of the ask's "yes" lines that stand without an ask; no refusal (the roll was the answer).
        // The helper's id; 0: nobody free or able to take it up, nothing said.
        public int SendUnaskedHelp(TaskForce group)
        {
            CommandTree tree = _state.Command;
            if (tree == null || tree.Help != null || group == null || !(FindHelper?.Invoke(group) is TaskForce helper))
                return 0;
            DateTime until = _state.Now.AddHours(GroupHelpHours);
            string by = TimeText.At(until, _state.Now);
            if (SendHelper?.Invoke(helper, group, $"{HelpJob}{group.Id}", $"follow {group.Name} until {by}") != true)
                return 0;
            tree.Help = new GroupHelp { HelperId = helper.Id, ForId = group.Id, Until = until, Unasked = true };
            string captain = Commanders.Title(_state, Commanders.PersonOf(_state, tree.NodeOf(helper.Id))), name = helper.Name;
            var voice = new Voice("unaskedgroup", Story.Hash($"{group.Id}:{_state.Now:yyyyMMddHH}"));
            _state.Tell(_state.PlayerSideId, $"{Career.SuperiorName(_state)}: {UnaskedLine(Temper(), voice, captain, name, by)}", MessageKind.Admiralty, MessageLevel.Routine);
            return helper.Id;
        }

        // ((G4) The ask's "yes" lines that stand without an ask, by his superior's temper. Left out: "Approved: ...", "You can have ... Then they
        // come back to me.", "... is yours until {by}. I want it back whole.")
        internal static string UnaskedLine(string temper, Voice voice, string captain, string name, string by) => temper switch
        {
            "sharp" => $"{captain} in {name} will follow you until {by}. Don't lose them.",
            "bold" => voice.Pick("yes", $"{captain} and {name} are on their way to you, until {by}. Use them.", $"I'm sending you {captain} with {name}, until {by}. Go and hit something."),
            "careful" => $"{captain} will bring {name} to you and stay until {by}. Look after them.",
            "staff" => $"{captain} and {name} are assigned to follow you until {by}.",
            _ => voice.Pick("yes", $"{captain} and {name} will follow you until {by}.", $"I've ordered {captain} to follow you with {name} until {by}."),
        };

        private static double RefuseChance(string temper) => temper switch
        {
            "sharp" => GroupRefuseSharp,
            "careful" => GroupRefuseCareful,
            "bold" => GroupRefuseBold,
            _ => GroupRefusePlain,
        };

        // ((Tests) Off: unasked help's end starts the ask's wait too (the old rule), to show its test fails.)
        internal static bool UnaskedLeavesAsksFree = true;

        // Every step while one is running (and at no cost otherwise): its time up, his group in port or sunk, the helper sunk, or the group no longer his. Not during a contact (as LoansBack).
        private void GroupHelpWatch()
        {
            CommandTree tree = _state.Command;
            if (tree?.Help == null || _state.PendingEngagement != null)
                return;
            GroupHelp help = tree.Help;
            TaskForce his = _state.TaskForces.FirstOrDefault(t => t.Id == help.ForId), helper = _state.TaskForces.FirstOrDefault(t => t.Id == help.HelperId);
            if (his != null && his.AtSea && helper != null && _state.Now < help.Until && Career.Commands(_state, his))
                return;
            tree.Help = null;
            // ((Rework P9, G5: help he did not ask for does not use up his asks) Unasked help starts no wait.)
            if (!help.Unasked || !UnaskedLeavesAsksFree)
                tree.NoHelpBefore = _state.Now.AddHours(GroupHelpWaitHours);
            if (helper == null || !(tree.NodeOf(helper.Id) is CommandNode node) || node.Job?.StartsWith(HelpJob) != true)
                return;
            // (A promotion has brought it inside his post: it is his now, nothing to let go, nothing to tell.)
            if (!tree.Automatic(node))
            {
                node.Job = null;
                node.TaskedBy = 0;
                node.Work = null;
                return;
            }
            // ((As Unwanted) In a chase: its sector lets it go once that is over.)
            if (tree.Memory?.TaskOf(helper.Id) != null)
                node.Work = null;
            else
            {
                // ((As Release does for any job a sector has given) Back to its sector's work; its Follow, with the group it followed in port, may have been refused meanwhile.)
                tree.Release(_state, node, helper);
                node.NeedsOrders = false;
                node.Doing = $"released from following {his?.Name ?? "a group now lost"}";
            }
            _state.Tell(_state.PlayerSideId, $"{helper.Name} leaves you and goes back to its sector's work.", MessageKind.Admiralty, MessageLevel.Routine, helper.Position, helper.Id);
        }
    }
}
