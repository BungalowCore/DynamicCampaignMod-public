using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;
using Noesis;
using SeaPower;

namespace DynamicCampaignMod.UI.Kit
{
    // A tab of a panel: its button (name, lit when chosen) and whether its content shows. A panel's view binds its
    // header to the strip's Items and each content block's Visibility to its tab (e.g. {Binding StocksTab.Visibility}).
    public sealed class PanelTab : Observable
    {
        private static readonly Brush OnBrush = new SolidColorBrush(Color.FromArgb(255, 0xF0, 0xA0, 0x30));
        private static readonly Brush OffBrush = new SolidColorBrush(Color.FromArgb(255, 0x94, 0x9A, 0xA1));

        private bool _chosen;

        public string Name { get; internal set; }
        public string ToolTip { get; internal set; }
        public ICommand Command { get; internal set; }
        public Brush Brush => _chosen ? OnBrush : OffBrush;
        // (0.22: the chosen tab was told by its colour alone) Bold, with a bar under it, when chosen.
        public FontWeight Weight => _chosen ? FontWeight.Bold : FontWeight.Normal;
        public Visibility BarVisibility => _chosen ? Visibility.Visible : Visibility.Hidden;
        public Visibility Visibility => _chosen ? Visibility.Visible : Visibility.Collapsed;
        internal bool Chosen => _chosen;
        // ((Rework Q1.0) The Q rules' tab (Kit/StripStyles.xaml's Tab): orange while chosen; the count beside the name in 11, "" for none.)
        public bool On => _chosen;
        private string _count = "";
        public string Count
        {
            get => _count;
            set
            {
                if (Set(ref _count, value ?? ""))
                    OnChanged(nameof(CountVisibility));
            }
        }
        public Visibility CountVisibility => _count.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        // ((Rework G6) A tab the panel doesn't offer now, left out of the row: the Shipyard's, by the Career post.)
        private bool _hidden;
        internal bool Hidden
        {
            get => _hidden;
            set
            {
                if (Set(ref _hidden, value))
                    OnChanged(nameof(TabVisibility));
            }
        }
        public Visibility TabVisibility => _hidden ? Visibility.Collapsed : Visibility.Visible;

        internal void Choose(bool chosen)
        {
            if (_chosen == chosen)
                return;
            _chosen = chosen;
            OnChanged(nameof(Brush));
            OnChanged(nameof(Weight));
            OnChanged(nameof(BarVisibility));
            OnChanged(nameof(Visibility));
            OnChanged(nameof(On));
        }
    }

    // A panel's tabs, the first chosen at the start.
    public sealed class TabStrip
    {
        public List<PanelTab> Items { get; }
        internal TabStrip(params (string Name, string ToolTip)[] tabs)
        {
            Items = tabs.Select(t => new PanelTab { Name = t.Name, ToolTip = t.ToolTip }).ToList();
            foreach (PanelTab item in Items)
            {
                PanelTab chosen = item;
                item.Command = new DelegateCommand(_ =>
                {
                    try
                    {
                        Choose(chosen);
                    }
                    catch (Exception e)
                    {
                        Plugin.Log.LogError($"Tab {chosen.Name}: {e}");
                    }
                });
            }
            Items[0].Choose(true);
        }

        internal PanelTab this[int index] => Items[index];

        // Called once another tab is chosen (a panel that refreshes only its visible tab fills it at once).
        internal Action Chosen;

        // ((Tutorial lessons 7 to 10) True when `tab` may not be chosen now (the panel said why itself): the Admiralty window's Command
        // and Commanders tabs while the lessons have not opened them. Null: every tab.
        internal Func<PanelTab, bool> Refuses;

        internal void Choose(PanelTab tab)
        {
            if (tab.Chosen || Refuses?.Invoke(tab) == true)
                return;
            foreach (PanelTab item in Items)
                item.Choose(item == tab);
            Chosen?.Invoke();
        }
    }
}
