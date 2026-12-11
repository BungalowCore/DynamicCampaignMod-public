using System.Collections.Generic;
using System.Windows.Input;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.UI.Kit;
using Noesis;

namespace DynamicCampaignMod.UI.Strategy
{
    // ((Rework Q1.3) The Logistics window's Depots, Airlifts and Fleet needs rows, in the same list
    // and detail look as the Bases tab. Each kept in place while listed (Core/Sim/RowSync), its texts set again only when they change.)

    // A depot of ours in the Depots list (rework N6): its name, what it makes a day, its damage from strikes (coloured), the lanes it feeds.
    public sealed class DepotRow : Observable
    {
        internal string BaseId;
        private string _output, _damage, _feeds;
        private Brush _damageBrush;
        private bool _selected;
        public string Name { get; internal set; }
        public string Output { get => _output; internal set => Set(ref _output, value); }
        public string Damage { get => _damage; internal set => Set(ref _damage, value); }
        public Brush DamageBrush { get => _damageBrush; internal set => Set(ref _damageBrush, value); }
        public string Feeds { get => _feeds; internal set => Set(ref _feeds, value); }
        public ICommand SelectCommand { get; internal set; }
        public bool Selected { get => _selected; internal set => Set(ref _selected, value); }
    }

    // A lane the selected depot feeds: its base, its quality and strain in their colours.
    public sealed class DepotLaneLine
    {
        public string To { get; internal set; }
        public string Quality { get; internal set; }
        public Brush QualityBrush { get; internal set; }
        public string Strain { get; internal set; }
        public Brush StrainBrush { get; internal set; }
    }

    // The selected depot on the Depots tab's right: its name, its output, its damage and repair (the rule in its tooltip), the lanes it feeds;
    // Open (its base screen) and Show (the map centred on it).
    public sealed class DepotDetail : Observable
    {
        internal string BaseId;
        private string _name = "", _output = "", _damage = "", _feeds = "";
        private Brush _damageBrush;
        private List<DepotLaneLine> _lanes = new List<DepotLaneLine>();
        private bool _shown;
        public string Name { get => _name; internal set => Set(ref _name, value ?? ""); }
        public string Output { get => _output; internal set => Set(ref _output, value ?? ""); }
        public string Damage { get => _damage; internal set => Set(ref _damage, value ?? ""); }
        public Brush DamageBrush { get => _damageBrush; internal set => Set(ref _damageBrush, value); }
        public string DamageTip => Core.Sim.LogisticsReadout.DepotDamageTip;
        public string Feeds { get => _feeds; internal set => Set(ref _feeds, value ?? ""); }
        public List<DepotLaneLine> Lanes { get => _lanes; internal set => Set(ref _lanes, value); }
        public ICommand OpenCommand { get; internal set; }
        public ICommand ShowCommand { get; internal set; }
        internal bool Shown
        {
            get => _shown;
            set
            {
                if (Set(ref _shown, value))
                {
                    OnChanged(nameof(Visibility));
                    OnChanged(nameof(NoneVisibility));
                }
            }
        }
        public Visibility Visibility => _shown ? Visibility.Visible : Visibility.Collapsed;
        public Visibility NoneVisibility => _shown ? Visibility.Collapsed : Visibility.Visible;
    }

    // A depot's airlift fleet in the Airlifts list (Sim/Airlift): its transport's profile and flag, the game's reference for its class, the
    // depot's name, the airfield it is kept at, its transports by type and what they are doing (ready, loading, in the air, in maintenance),
    // and a flight more bought for points.
    public sealed class AirliftFleetRow : FleetPictureRow
    {
        internal string DepotId;
        private string _field, _transports, _status, _buyText, _buyTip;
        private bool _canBuy;
        public string Field { get => _field; internal set => Set(ref _field, value); }
        public string Transports { get => _transports; internal set => Set(ref _transports, value); }
        public string Status { get => _status; internal set => Set(ref _status, value); }
        public string BuyText { get => _buyText; internal set => Set(ref _buyText, value); }
        public string BuyFlightTip { get => _buyTip; internal set => Set(ref _buyTip, value); }
        public bool CanBuy { get => _canBuy; internal set => Set(ref _canBuy, value); }
        public ICommand BuyFlightCommand { get; internal set; }
        // (Its transport type shown, for its picture.)
        internal string UnitIni;
    }

    // A base of ours an airlift could be sent to now (Airlift.Destinations): what it lacks, the fleet that would fly and how far (none in reach:
    // the button is off, its tooltip says why), a danger on the way, Send airlift and Open.
    public sealed class AirliftDestinationRow : Observable
    {
        internal string BaseId;
        private string _name, _lack, _from, _danger, _sendTip;
        private bool _canSend;
        public string Name { get => _name; internal set => Set(ref _name, value); }
        public string Lack { get => _lack; internal set => Set(ref _lack, value); }
        public string From { get => _from; internal set => Set(ref _from, value); }
        public string Danger
        {
            get => _danger;
            internal set
            {
                if (Set(ref _danger, value))
                    OnChanged(nameof(DangerVisibility));
            }
        }
        public Visibility DangerVisibility => string.IsNullOrEmpty(_danger) ? Visibility.Collapsed : Visibility.Visible;
        public bool CanSend { get => _canSend; internal set => Set(ref _canSend, value); }
        public string SendTip { get => _sendTip; internal set => Set(ref _sendTip, value); }
        public ICommand SendCommand { get; internal set; }
        public ICommand OpenCommand { get; internal set; }
    }

    // A ship of ours that needs fuel or weapons, as the Fleet panel's ship rows: her profile, flag, name, class · type and the game's reference
    // for her class, her task force and where it is, her fuel and ammunition with their bars.
    public sealed class NeedShipRow : FleetPictureRow
    {
        internal Hull Ship;
        internal TaskForce Group;
        internal bool Nuclear, Unarmed;
        private string _where;
        public string Type { get; internal set; }
        public string Where { get => _where; internal set => Set(ref _where, value); }
        public FleetGauge Fuel { get; } = new FleetGauge("fuel");
        public FleetGauge Ammo { get; } = new FleetGauge("ammo");
    }
}
