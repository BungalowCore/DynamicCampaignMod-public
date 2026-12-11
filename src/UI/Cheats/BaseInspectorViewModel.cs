using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.UI.Kit;

namespace DynamicCampaignMod.UI.Cheats
{
    // A part of the inspector: its heading and its lines.
    public sealed class InspectionSection
    {
        public string Heading { get; internal set; }
        public List<string> Lines { get; internal set; }
    }

    // (Atlantic 1972) The test menu's base inspector: everything at an enemy base past the fog (Core/Intel/BaseInspection), opened by
    // double-clicking the base while "Inspect enemy bases" is on in the test menu (CampaignUI.OpenBase). Read-only. Read on every UI
    // tick (WindowService), its rows replaced only when what they say changes (as BaseScreenViewModel's signatures: the list isn't
    // rebuilt under the mouse four times a second). Bound by BaseInspector.xaml.
    public sealed class BaseInspectorViewModel : ViewModel
    {
        private readonly CampaignSim _sim;
        private readonly BaseDefinition _base;
        private string _signature;

        internal BaseInspectorViewModel(CampaignSim sim, BaseDefinition b, Action close)
        {
            _sim = sim;
            _base = b;
            Title = $"{b.name.ToUpperInvariant()}, AS IT STANDS";
            CloseCommand = Command("Close the base inspector", close);
            Refresh();
        }

        public string Title { get; }
        public string When { get; private set; }
        public List<InspectionSection> Sections { get; private set; }
        public ICommand CloseCommand { get; }

        public override void Refresh()
        {
            string when = $"Test menu, past the fog of war: {_sim.State.Now:yyyy-MM-dd HH:mm}Z";
            if (when != When)
            {
                When = when;
                OnChanged(nameof(When));
            }
            List<BaseInspection.Section> sections = BaseInspection.Of(_sim.State, _sim.Catalog, _sim.Invasions, _base);
            string signature = string.Join("\n", sections.Select(s => s.Heading + "\n" + string.Join("\n", s.Lines)));
            if (signature == _signature)
                return;
            _signature = signature;
            Sections = sections.Select(s => new InspectionSection { Heading = s.Heading, Lines = s.Lines }).ToList();
            OnChanged(nameof(Sections));
        }
    }
}
