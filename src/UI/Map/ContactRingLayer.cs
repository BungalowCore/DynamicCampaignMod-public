using System;
using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.Game.Mirror;
using DynamicCampaignMod.UI.Kit;
using Noesis;
using SeaPower;
using SeapowerUI.ViewModels;
using MapPanel = MapControl.MapPanel;

namespace DynamicCampaignMod.UI.Map
{
    // ((1.0.4 contact rings, S5) The map layer "Contact ring" (the LAYERS switch, off by default:
    // ModOptions.ShowContactRing): while a task force he commands is selected, its contact ring round it, solid, 1.5 thick, in the
    // friendly colour, labelled at its top as the pending contact's outlines are ("Contact ring · Medium · 80 nm", shrunk "Contact ring · Far ·
    // 75 nm · night, heavy rain": Map/ContactRingTexts). Never an enemy's, never a flight's. Made as HorizonLayer: the game's line in a group of its
    // own (GlobeLines.Ring), the ring worked out again at most once a real second (Battles.RingOf) or at once for a new selection, its points made
    // again only when its radius or the group moved; nothing while hidden or nothing of ours is selected.
    internal sealed class ContactRingLayer
    {
        private const int Points = 72;
        private const double RedrawNm = 0.5, MoveNm = 0.2, RecomputeSeconds = 1;
        private readonly CampaignSim _sim;
        private readonly MapMirror _mirror;
        private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
        private Grid _root;
        private Canvas _lines;
        private MapPanel _panel;
        private BakedLine _ring;
        private Border _label;
        private object _selection;
        private double _nm, _drawnNm;
        private string _text;
        private GeoPoint _centre;

        public ContactRingLayer(CampaignSim sim, MapMirror mirror)
        {
            _sim = sim;
            _mirror = mirror;
        }

        public bool Hidden { get; set; }

        public void Attach()
        {
            _root = new Grid { IsHitTestVisible = false };
            _lines = new Canvas { IsHitTestVisible = false };
            _panel = MapBinding.Bind(new MapPanel { IsHitTestVisible = false });
            Color friendly = GameMapColors.Friendly.A > 0 ? GameMapColors.Friendly : Color.FromArgb(255, 0, 0, 255);
            _label = EngagementLayer.Label(Color.FromArgb(255, friendly.R, friendly.G, friendly.B));
            _panel.Children.Add(_label);
            _root.Children.Add(_lines);
            _root.Children.Add(_panel);
            Singleton<CampaignViewModel>.Instance.Map.Map.ForegroundElements.Add(_root);
        }

        public void Detach()
        {
            if (_root != null && Singleton<CampaignViewModel>.InstanceExists())
                Singleton<CampaignViewModel>.Instance.Map?.Map?.ForegroundElements.Remove(_root);
            _root = null;
            _lines = null;
            _ring = null;
            _label = null;
            _selection = null;
            _text = null;
        }

        // Every frame: the selection now (CampaignViewModel.SelectedGroup). Only a new selection or a real second gone by does anything: the group
        // checked, its ring worked out again, its points made again when its radius or its place moved (an array, no LINQ).
        public void Follow(object selection)
        {
            if (_lines == null)
                return;
            if (Hidden)
            {
                Hide();
                _selection = null;
                return;
            }
            // (Between two recomputes nothing at all: the ring, its label and their place stand as last drawn.)
            bool fresh = !ReferenceEquals(selection, _selection);
            if (!fresh && _clock.Elapsed.TotalSeconds < RecomputeSeconds)
                return;
            _clock.Restart();
            TaskForce group = Ours(selection);
            _selection = selection;
            if (group == null || _panel.ParentMap == null)
            {
                Hide();
                return;
            }
            var ring = _sim.Battles.RingOf(group);
            _nm = ring.Nm;
            string text = ContactRingTexts.LayerLabel(ring);
            if (text != _text)
            {
                _text = text;
                ((TextBlock)_label.Child).Text = text;
            }
            if (_nm <= 0)
            {
                Hide();
                return;
            }
            bool redraw = fresh;
            if (_ring == null || _ring.ParentMap == null)
            {
                Color friendly = GameMapColors.Friendly.A > 0 ? GameMapColors.Friendly : Color.FromArgb(255, 0, 0, 255);
                GlobeLines.LetGo(_lines);
                _lines.Children.Clear();
                _ring = MapBinding.Bind(new BakedLine { Stroke = new SolidColorBrush(Color.FromArgb(220, friendly.R, friendly.G, friendly.B)), StrokeThickness = 1.5f, IsHitTestVisible = false, GlobeGroup = GlobeLines.Ring });
                _ring.ParentMap = _panel.ParentMap;
                _lines.Children.Add(_ring);
                redraw = true;
            }
            _ring.Visibility = Visibility.Visible;
            _label.Visibility = Visibility.Visible;
            if (!redraw && Math.Abs(_nm - _drawnNm) <= RedrawNm && GeoPoint.DistanceNm(group.Position, _centre) <= MoveNm)
                return;
            _centre = group.Position;
            _drawnNm = _nm;
            var points = new GeoPosition[Points + 1];
            for (int i = 0; i <= Points; i++)
                points[i] = GameGeo.PositionAlong(_centre, GeoPoint.Offset(_centre, i * 360.0 / Points, _nm));
            _ring.Locations = points;
            MapPanel.SetLocation(_label, GameGeo.Location(new GeoPoint(_centre.Lat + _nm / 60, _centre.Lon)));
        }

        private void Hide()
        {
            if (_ring != null)
                _ring.Visibility = Visibility.Collapsed;
            if (_label != null)
                _label.Visibility = Visibility.Collapsed;
        }

        // The selected task force when it is one he commands (ContactRingTexts.Shown: his side's, still in the campaign, Career.Commands; never an
        // enemy's, never a flight); else null. Asked once a second.
        private TaskForce Ours(object selection) => _mirror.MoverOf(selection) is TaskForce group && ContactRingTexts.Shown(_sim.State, group) ? group : null;
    }
}
