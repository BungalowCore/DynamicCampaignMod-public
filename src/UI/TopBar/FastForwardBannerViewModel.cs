using System;
using System.Windows.Input;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Game.Session;
using DynamicCampaignMod.UI.Kit;

namespace DynamicCampaignMod.UI.TopBar
{
    // (Rework E2: the map is blurred behind a banner and the player has no control except STOP) The banner over the blurred
    // campaign screen while a fast-forward runs (FastForwardBanner.xaml): "Fast-forward until …", the campaign's time now and how far it
    // has come, and STOP (Space and Esc too: the driver).
    public sealed class FastForwardBannerViewModel : ViewModel
    {
        private readonly CampaignSim _sim;
        private readonly FastForwardRecord _record;

        internal FastForwardBannerViewModel(CampaignSim sim, FastForwardRecord record, Action stop)
        {
            _sim = sim;
            _record = record;
            Title = $"Fast-forward {FastForwarding.Describe(record)}";
            StopCommand = Command("Stop the fast-forward", stop);
            Refresh();
        }

        public string Title { get; }
        public ICommand StopCommand { get; }
        public string Hint => "Space or Esc to stop";

        private string _now;
        public string Now { get => _now; private set => Set(ref _now, value); }

        public override void Refresh()
        {
            DateTime now = _sim.State.Now;
            TimeSpan gone = now - _record.Started;
            Now = $"Now {TimeText.At(now)} · {(gone.TotalHours >= 48 ? $"{gone.TotalDays:0.#} days" : $"{gone.TotalHours:0.#} hours")} on"
                  + (_record.Contacts.Count > 0 ? $" · {_record.Contacts.Count} contact{(_record.Contacts.Count == 1 ? "" : "s")} settled" : "");
        }
    }
}
