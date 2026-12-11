using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.Game.Session;
using DynamicCampaignMod.UI.Kit;
using Noesis;

namespace DynamicCampaignMod.UI.TopBar
{
    // (Rework E2) The top bar's FAST-FORWARD menu (FastForwardMenu.xaml): "Until something needs me", "Until a date" (a day of the
    // next DaysAhead and a whole hour, Z), and "Until <operation> is ready" for each of the player's Admiralty operations under way (only
    // then). Each begins the run (CampaignUI.StartFastForward), or says here why it can't. The stops ticked in the Options panel, and those
    // that always stop, said under them.
    public sealed class FastForwardMenuViewModel : ViewModel
    {
        public const int DaysAhead = 30;

        private readonly CampaignSim _sim;
        private readonly Func<FastForwardTarget, DateTime?, int, string> _start;
        private readonly List<DateTime> _days = new List<DateTime>();

        internal FastForwardMenuViewModel(CampaignSim sim, Func<FastForwardTarget, DateTime?, int, string> start)
        {
            _sim = sim;
            _start = start;
            DateTime today = sim.State.Now.Date;
            for (int i = 0; i <= DaysAhead; i++)
                _days.Add(today.AddDays(i));
            Days = _days.Select(TimeText.Day).ToList();
            Hours = Enumerable.Range(0, 24).Select(h => $"{h:00}:00Z").ToList();
            // (A day on, at this hour: the commonest wait.)
            _day = Days[1];
            _hour = Hours[sim.State.Now.Hour];
            NeedsMeCommand = Command("Fast-forward until something needs me", () => Begin(FastForwardTarget.NeedsMe, null, 0));
            DateCommand = Command("Fast-forward until a date", () =>
            {
                int day = Days.IndexOf(SelectedDay), hour = Hours.IndexOf(SelectedHour);
                Begin(FastForwardTarget.Date, _days[Math.Max(0, day)].AddHours(Math.Max(0, hour)), 0);
            });
            Refresh();
        }

        public ICommand NeedsMeCommand { get; }
        public ICommand DateCommand { get; }
        public List<string> Days { get; }
        public List<string> Hours { get; }
        private string _day, _hour;
        public string SelectedDay { get => _day; set { if (value != null) Set(ref _day, value); } }
        public string SelectedHour { get => _hour; set { if (value != null) Set(ref _hour, value); } }

        private List<RowCommand> _operations = new List<RowCommand>();
        public List<RowCommand> Operations { get => _operations; private set => Set(ref _operations, value); }
        public Visibility OperationsVisibility => Operations.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        private string _refusal;
        public string Refusal { get => _refusal; private set { if (Set(ref _refusal, value)) OnChanged(nameof(RefusalVisibility)); } }
        public Visibility RefusalVisibility => string.IsNullOrEmpty(Refusal) ? Visibility.Collapsed : Visibility.Visible;

        private string _stops;
        public string StopsText { get => _stops; private set => Set(ref _stops, value); }
        // ((1.0 pass) As FastForwardStops.Always has them: a group out of fuel and an enemy warning too.)
        // ((1.0.1 package 7, item 4) Not "your commander decorated" with award windows off: an award then stops nothing, Core/Sim/Awards.Quiet.)
        public string AlwaysText => $"Always: a war-will threshold, an enemy peace offer, an enemy landing, an enemy warning, a base lost, our landing ashore or beaten, a group out of fuel, {(Awards.Quiet ? "" : "your commander decorated, ")}HQ's papers (Career).";

        private void Begin(FastForwardTarget target, DateTime? until, int operationId) => Refusal = _start(target, until, operationId);

        private string _signature;

        public override void Refresh()
        {
            List<AdmiraltyOperation> running = Core.Sim.FastForward.RunningOperations(_sim.State);
            string signature = string.Join(",", running.Select(o => $"{o.Id}:{Core.Sim.FastForward.ActivePhase(_sim.State, o)?.Phase}"));
            if (signature != _signature)
            {
                _signature = signature;
                Operations = running.Select(o =>
                {
                    AdmiraltyOrder phase = Core.Sim.FastForward.ActivePhase(_sim.State, o);
                    int id = o.Id;
                    return new RowCommand($"Until {o.Name} is ready", Command($"Fast-forward until {o.Name} is ready", () => Begin(FastForwardTarget.Operation, null, id)),
                        $"Runs until phase {phase?.Phase} ({phase?.Title}) is over: done, failed or called off, and the next phase begins or the operation ends.");
                }).ToList();
                OnChanged(nameof(OperationsVisibility));
            }
            FastForwardStops stops = ModOptions.Current.FastForwardStops();
            var on = new List<string>();
            if (stops.ImportantBattle)
                on.Add("an important battle");
            if (stops.Admiralty)
                on.Add("an Admiralty offer or phase");
            if (stops.BaseAttacked)
                on.Add("our base attacked");
            if (stops.Raids)
                on.Add("a raid inbound");
            if (stops.AnyContact)
                on.Add("any contact");
            if (stops.ConvoysAndLanes)
                on.Add("a convoy or lane attacked");
            if (stops.GroupsIdleOrLow)
                on.Add("a group idle or low on fuel or ammunition");
            if (stops.Deliveries)
                on.Add("a delivery arrived");
            // ((Rework H4) The land fronts'.)
            if (stops.Fronts)
                on.Add("a front moving");
            if (stops.BaseThreatened)
                on.Add("one of our bases threatened by the front");
            // ((Rework F1))
            if (stops.CommanderNeedsOrders)
                on.Add("a task force needing orders");
            StopsText = on.Count == 0 ? "Your stops (Options, Clock and alerts: STOP FAST-FWD): none ticked." : $"Your stops (Options, Clock and alerts: STOP FAST-FWD): {Story.Join(on)}.";
        }
    }
}
