using System;
using System.Windows.Input;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.UI.Kit;
using Noesis;

namespace DynamicCampaignMod.UI.Details
{
    // ((Rework G9-6) Ask for a group on the task force panel, beside Ask for air
    // cover, for a group of his at sea, from any post with a superior (Admiralty.AskForGroup): available, the button; running, the state in its place, lit and not to be pressed again,
    // and a line in the Overview; refused, his superior's portrait and line under the buttons for an hour; nobody to send or the wait after the last, greyed with the reason. As AirCoverAsk:
    // Refresh compares integers, made again only on a change; who is free (the costly look) only on a slow clock.
    public sealed class GroupHelpAsk : ViewModel
    {
        public const double SaidHours = 1;
        // (Whether anyone is free, every ten minutes of the clock: the look builds what his side knows.)
        internal const int FreeEveryMinutes = 10;

        private readonly CampaignSim _sim;
        private readonly TaskForce _group;
        private readonly Func<string, ImageSource> _portrait;
        private readonly ViewSignature _signature = new ViewSignature(), _askSignature = new ViewSignature();
        private DateTime _saidAt;
        private int _said, _saidFor = -1;
        private GroupAsk _ask = GroupAsk.NotOffered;
        private string _text = "Ask for a group", _tip = "", _saidWho = "", _saidLine = "", _reason = "", _until = "", _with = "";
        private ImageSource _saidPortrait;
        private Visibility _buttonVisibility = Visibility.Collapsed, _runningVisibility = Visibility.Collapsed, _greyedVisibility = Visibility.Collapsed, _saidVisibility = Visibility.Collapsed,
            _saidPortraitVisibility = Visibility.Collapsed, _reasonVisibility = Visibility.Collapsed;
        // (For the tests: what was made again, and the costly look.)
        internal int Builds { get; private set; }
        internal int FreeLooks { get; private set; }

        internal GroupHelpAsk(CampaignSim sim, TaskForce group, Func<string, ImageSource> portrait)
        {
            _sim = sim;
            _group = group;
            _portrait = portrait;
            AskCommand = Command("Ask for a group", Ask);
            Refresh();
        }

        public ICommand AskCommand { get; }
        public string Text { get => _text; private set => Set(ref _text, value); }
        public string Tip { get => _tip; private set => Set(ref _tip, value); }
        public Visibility ButtonVisibility { get => _buttonVisibility; private set => Set(ref _buttonVisibility, value); }
        public Visibility RunningVisibility { get => _runningVisibility; private set => Set(ref _runningVisibility, value); }
        public Visibility GreyedVisibility { get => _greyedVisibility; private set => Set(ref _greyedVisibility, value); }
        public string SaidWho { get => _saidWho; private set => Set(ref _saidWho, value); }
        public string SaidLine { get => _saidLine; private set => Set(ref _saidLine, value); }
        public ImageSource SaidPortrait { get => _saidPortrait; private set => Set(ref _saidPortrait, value); }
        public Visibility SaidPortraitVisibility { get => _saidPortraitVisibility; private set => Set(ref _saidPortraitVisibility, value); }
        public Visibility SaidVisibility { get => _saidVisibility; private set => Set(ref _saidVisibility, value); }
        public string Reason { get => _reason; private set => Set(ref _reason, value); }
        public Visibility ReasonVisibility { get => _reasonVisibility; private set => Set(ref _reasonVisibility, value); }
        // The Overview's line while it runs: "Until 14:30Z" in the game's orange, then " · DESRON 23, 40 nm astern"; "" otherwise.
        internal string Until { get => _until; private set => _until = value; }
        internal string With { get => _with; private set => _with = value; }

        public override void Refresh()
        {
            CampaignState state = _sim.State;
            CommandTree tree = state.Command;
            int minute = (int)(state.Now.Ticks / TimeSpan.TicksPerMinute);
            GroupHelp help = tree?.Help;
            bool waited = tree == null || state.Now >= tree.NoHelpBefore;
            if (_askSignature.Begin().Add(tree?.PlayerNodeId ?? 0).Add(_group.AtSea).Add(help?.HelperId ?? 0).Add(help?.ForId ?? 0).Add(waited).Add(minute / FreeEveryMinutes).Changed())
            {
                _ask = _sim.Admiralty.GroupAskOf(_group);
                if (_ask == GroupAsk.Available)
                {
                    FreeLooks++;
                    if (!_sim.Admiralty.HasFreeGroup(_group))
                        _ask = GroupAsk.NoFreeGroup;
                }
            }
            bool running = _ask == GroupAsk.Running;
            bool said = _said > 0 && (state.Now - _saidAt).TotalHours < SaidHours;
            long ends = _ask == GroupAsk.Waiting ? tree.NoHelpBefore.Ticks : help?.Until.Ticks ?? 0;
            if (_signature.Begin().Add((int)_ask).Add(said).Add(_said).Add(ends).Add(running ? minute : 0).Changed())
                Build(state, said);
        }

        private void Build(CampaignState state, bool said)
        {
            Builds++;
            bool free = _ask == GroupAsk.Available, running = _ask == GroupAsk.Running, greyed = _ask is GroupAsk.NoFreeGroup or GroupAsk.Waiting or GroupAsk.Elsewhere;
            ButtonVisibility = free ? Visibility.Visible : Visibility.Collapsed;
            RunningVisibility = running ? Visibility.Visible : Visibility.Collapsed;
            GreyedVisibility = greyed ? Visibility.Visible : Visibility.Collapsed;
            ReasonVisibility = greyed ? Visibility.Visible : Visibility.Collapsed;
            // (A no now starts a wait: his words stay shown above the wait's reason.)
            SaidVisibility = (free || _ask == GroupAsk.Waiting) && said ? Visibility.Visible : Visibility.Collapsed;
            Until = With = "";
            if (_ask == GroupAsk.NotOffered)
                return;
            Admiralty admiralty = _sim.Admiralty;
            CommandTree tree = state.Command;
            Text = "Ask for a group";
            string superior = admiralty.SuperiorTitle();
            bool named = Commanders.PersonOf(state, Career.SuperiorNode(state)) != null;
            switch (_ask)
            {
                case GroupAsk.Running:
                    TaskForce helper = admiralty.HelperOf(_group);
                    string clock = TimeText.Clock(tree.Help.Until);
                    Text = $"{helper?.Name} following you until {clock.TrimEnd('Z')}";
                    Tip = $"{helper?.Name} is following you until {clock}";
                    Until = $"Until {clock}";
                    With = helper == null ? "" : $" · {helper.Name}, {(helper.AtSea ? $"{GeoPoint.DistanceNm(helper.Position, _group.Position):0} nm astern" : $"sailing from {state.Base(helper.PortId)?.name}")}";
                    break;
                case GroupAsk.Available:
                    Tip = $"Ask {superior} for another group: {admiralty.GroupAskSource()} follows you for up to {Admiralty.GroupHelpHours:0} h. One at a time, and not again for {Admiralty.GroupHelpWaitHours:0} h after. {(named ? "He" : "It")} may say no, and then is not asked again for {Admiralty.GroupRefusedWaitHours:0} h.";
                    break;
                case GroupAsk.NoFreeGroup:
                    Tip = $"No free group {admiralty.GroupAskPlace()}";
                    Reason = $"{Tip}: all have work or are in port.";
                    break;
                case GroupAsk.Waiting:
                    Reason = Tip = $"No other group can be asked for before {TimeText.At(tree.NoHelpBefore, state.Now)}.";
                    break;
                case GroupAsk.Elsewhere:
                    TaskForce away = state.TaskForces.Find(t => t.Id == tree.Help.HelperId), him = state.TaskForces.Find(t => t.Id == tree.Help.ForId);
                    Reason = Tip = $"One at a time: {away?.Name} is following {him?.Name} until {TimeText.At(tree.Help.Until, state.Now)}.";
                    break;
            }
        }

        private void Ask()
        {
            CampaignState state = _sim.State;
            RequestResult answer = _sim.Admiralty.AskForGroup(_group);
            if (answer.Answer == RequestAnswer.Approved)
                _said = 0;
            else
            {
                _said++;
                _saidAt = state.Now;
                SaidWho = answer.Reply != null ? $"{_sim.Admiralty.SuperiorTitle()}: " : "";
                SaidLine = answer.Reply != null ? $"“{answer.Reply}”" : answer.Refused;
                // (His portrait once, not at each no: a post with nobody named has none.)
                int person = Commanders.PersonOf(state, Career.SuperiorNode(state))?.Id ?? 0;
                if (person != _saidFor)
                {
                    _saidFor = person;
                    SaidPortrait = person == 0 ? null : _portrait?.Invoke(CommanderView.PortraitOf(state, Commanders.PersonOf(state, Career.SuperiorNode(state))));
                }
                SaidPortraitVisibility = SaidPortrait != null && answer.Reply != null ? Visibility.Visible : Visibility.Collapsed;
            }
            // (Asked again, the answer may have changed what can be: the state looked at again now.)
            _askSignature.Reset();
            Refresh();
        }
    }
}
