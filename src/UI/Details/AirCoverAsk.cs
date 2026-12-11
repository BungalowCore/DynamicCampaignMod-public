using System;
using System.Windows.Input;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.UI.Kit;
using Noesis;

namespace DynamicCampaignMod.UI.Details
{
    // (Rework G6) Ask for air cover on the task force panel,
    // from Captain up, for a group of his at sea, free, even with no threat known (Admiralty.AskAirCover): the button; running, the state in its
    // place, lit and not to be pressed again ("Air cover until 14:30") and a line in the Overview; refused, one line under the buttons in his superior's
    // voice. Theatre Commander: none of this. Refresh compares integers (the post, the group, the clock while it runs), made again only on a change.
    public sealed class AirCoverAsk : ViewModel
    {
        // (A refusal stays up this long, then the sea has moved on.)
        public const double SaidHours = 1;

        private readonly CampaignSim _sim;
        private readonly TaskForce _group;
        private readonly ViewSignature _signature = new ViewSignature(), _commandSignature = new ViewSignature();
        private DateTime _saidAt;
        private int _said;
        private bool _offered;
        private string _text = "", _tip = "", _saidWho = "", _saidLine = "", _until = "", _onStation = "";
        private Visibility _buttonVisibility = Visibility.Collapsed, _runningVisibility = Visibility.Collapsed, _saidVisibility = Visibility.Collapsed;
        // (For the tests: what was made again.)
        internal int Builds { get; private set; }

        internal AirCoverAsk(CampaignSim sim, TaskForce group)
        {
            _sim = sim;
            _group = group;
            AskCommand = Command("Ask for air cover", Ask);
            Refresh();
        }

        public ICommand AskCommand { get; }
        public string Text { get => _text; private set => Set(ref _text, value); }
        public string Tip { get => _tip; private set => Set(ref _tip, value); }
        public Visibility ButtonVisibility { get => _buttonVisibility; private set => Set(ref _buttonVisibility, value); }
        public Visibility RunningVisibility { get => _runningVisibility; private set => Set(ref _runningVisibility, value); }
        public string SaidWho { get => _saidWho; private set => Set(ref _saidWho, value); }
        public string SaidLine { get => _saidLine; private set => Set(ref _saidLine, value); }
        public Visibility SaidVisibility { get => _saidVisibility; private set => Set(ref _saidVisibility, value); }
        // The Overview's line while it runs: "Until 14:30Z" in the game's orange, then who is on station ("" while none is up yet); "" otherwise.
        internal string Until { get => _until; private set => _until = value; }
        internal string OnStation { get => _onStation; private set => _onStation = value; }

        public override void Refresh()
        {
            CampaignState state = _sim.State;
            int minute = (int)(state.Now.Ticks / TimeSpan.TicksPerMinute);
            // (Whether it is his to ask for: the tree walked only on a change of post, of port or sea, or a new clock minute.)
            if (_commandSignature.Begin().Add(state.Command?.PlayerNodeId ?? 0).Add(_group.AtSea).Add(minute).Changed())
                _offered = Offered(state);
            bool running = _offered && _group.AirCoverUntil > state.Now;
            bool said = _said > 0 && (state.Now - _saidAt).TotalHours < SaidHours;
            if (_signature.Begin().Add(_offered).Add(running).Add(said).Add(_said).Add(_group.AirCoverUntil.Ticks).Add(running ? minute : 0).Changed())
                Build(state, _offered, running, said);
        }

        private bool Offered(CampaignState state) =>
            Career.On(state) && Career.PlayerNode(state) != null && _group.AtSea && state.IsPlayerSide(_group.SideId) && Career.Commands(state, _group);

        private void Build(CampaignState state, bool offered, bool running, bool said)
        {
            Builds++;
            ButtonVisibility = offered && !running ? Visibility.Visible : Visibility.Collapsed;
            RunningVisibility = running ? Visibility.Visible : Visibility.Collapsed;
            SaidVisibility = offered && !running && said ? Visibility.Visible : Visibility.Collapsed;
            if (!offered)
            {
                Until = OnStation = "";
                return;
            }
            string clock = TimeText.Clock(_group.AirCoverUntil);
            Text = running ? $"Air cover until {clock.TrimEnd('Z')}" : "Ask for air cover";
            Tip = running ? $"Fighters are over this group until {clock}"
                : $"Ask {_sim.Admiralty.SuperiorTitle()} for fighters over this group for {Admiralty.AirCoverHours:0} hours. Free; he says no only if nothing of ours can reach you";
            Until = running ? $"Until {clock}" : "";
            OnStation = running && _sim.Admiralty.AirCoverOnStation(_group) is string up ? $" · {up}" : "";
        }

        private void Ask()
        {
            CampaignState state = _sim.State;
            RequestResult answer = _sim.Admiralty.AskAirCover(_group);
            if (answer.Answer == RequestAnswer.Approved)
                _said = 0;
            else
            {
                _said++;
                _saidAt = state.Now;
                SaidWho = answer.Reply != null ? $"{_sim.Admiralty.SuperiorTitle()}: " : "";
                SaidLine = answer.Reply != null ? $"“{answer.Reply}”" : answer.Refused;
            }
            Refresh();
        }
    }
}
