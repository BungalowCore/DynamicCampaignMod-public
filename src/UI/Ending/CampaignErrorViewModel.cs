using System;
using System.Windows.Input;
using DynamicCampaignMod.UI.Kit;
using Noesis;

namespace DynamicCampaignMod.UI.Ending
{
    // Something went wrong in the campaign (0.22: the simulation failing frame after frame, Game/Session/CampaignDriver; part
    // of the campaign map not coming up, CampaignSession): what, where the log is, and the way back to the last autosave if
    // there is one; Close leaves the campaign as it is. Shown by CampaignUI.ShowError. Bound by CampaignError.xaml.
    public sealed class CampaignErrorViewModel : ViewModel
    {
        internal CampaignErrorViewModel(string title, string text, string autosave, Func<string> loadAutosave, Action close)
        {
            Title = title;
            Text = text;
            AutosaveText = autosave == null ? "No autosave of this campaign to go back to." : $"Last autosave: {autosave}";
            LoadVisibility = autosave == null ? Visibility.Collapsed : Visibility.Visible;
            LoadCommand = Command("Load the last autosave", () =>
            {
                string failed = loadAutosave();
                if (failed == null)
                    close();
                else
                {
                    Problem = failed;
                    OnChanged(nameof(Problem));
                }
            });
            CloseCommand = Command("Close the error panel", close);
        }

        public string Title { get; }
        public string Text { get; }
        public string AutosaveText { get; }
        public string Problem { get; private set; } = "";
        public Visibility LoadVisibility { get; }
        public ICommand LoadCommand { get; }
        public ICommand CloseCommand { get; }

        public override void Refresh() { }
    }
}
