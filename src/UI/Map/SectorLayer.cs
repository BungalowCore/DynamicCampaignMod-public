using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Game.Mirror;
using Noesis;
using SeaPower;
using SeapowerUI;
using SeapowerUI.ViewModels;
using UnityEngine;
using Color = Noesis.Color;
using GeoBounds = DynamicCampaignMod.Core.Data.GeoBounds;
using MapBase = MapControl.MapBase;
using MapPanel = MapControl.MapPanel;
using TextureFormat = UnityEngine.TextureFormat;

namespace DynamicCampaignMod.UI.Map
{
    // (Rework F3: borders as a map filter, the map layer and a Command tab grouped by fleet and sector) The player's side's
    // sectors on the map: the borders between them over the sea (Core/Sim/SectorMap.BordersOf: from the baked raster, chained, simplified and
    // rounded as the land borders), thin and light, a fleet's outer border a little stronger than a border between two sectors of one fleet;
    // each sector's name at its label point (the baked SectorMap.Labels: its sea farthest from land and the other sectors), small capitals.
    // Faded far out (lines: gone at GonePpd, whole from FullPpd; names about two zoom steps later), as the land borders. Options' "Sector borders" (on by
    // default) shows or hides it; under the deployment scene, hidden. A campaign without sectors: nothing made. Each border one BakedLine,
    // made once, handed to the game's line renderer (GlobeLines' "sector" group).
    // (The LAYERS toggle "Fleet areas" (off by default), on its own: our fleets' sea washed each in its
    // colour (Core/Sim/FleetAreas.Pixels: ONE texture over the sector map's window, draped on the globe over the land tint and under the fog
    // (GlobeDrape.FleetAreas, globe map, package 4): made once; its GPU texture let go when switched off), and each fleet's name in big spaced capitals at its
    // widest open sea (FleetAreas.NamePoints), whole zoomed out up to FleetNameFullPpd, gone from FleetNameGonePpd, where the sector names come
    // in. With it on, the sector lines are fainter (so that the map isn't too busy): those between one fleet's
    // sectors about half, those between two fleets a little; switched only when the toggle changes.)
    internal sealed class SectorLayer
    {
        private const double MetresPerDegree = 111319.49079327358;
        // (Pixels a degree: the opening view is 22; whole from 8, gone at 4, as the land borders, FrontCounters.BorderFullPpd / BorderGonePpd.)
        public const double FullPpd = 8, GonePpd = 4, NameFullPpd = MapLabelSet.SectorNameFullPpd, NameGonePpd = MapLabelSet.SectorNameGonePpd;
        // (The fleets' names: whole zoomed out to here, gone from here in: the sector names, from 16, take over.)
        public const double FleetNameFullPpd = 12, FleetNameGonePpd = 22;
        public const float FleetNameSize = 26;

        private static readonly SolidColorBrush SectorBrush = new SolidColorBrush(Color.FromArgb(120, 0xE6, 0xEE, 0xF5)),
            FleetBrush = new SolidColorBrush(Color.FromArgb(185, 0xE6, 0xEE, 0xF5)),
            FadedSectorBrush = new SolidColorBrush(Color.FromArgb(55, 0xE6, 0xEE, 0xF5)), FadedFleetBrush = new SolidColorBrush(Color.FromArgb(150, 0xE6, 0xEE, 0xF5)),
            Text = new SolidColorBrush(Color.FromArgb(200, 0xDD, 0xE7, 0xF0)), Halo = new SolidColorBrush(Color.FromArgb(200, 0x14, 0x1C, 0x26));

        private readonly CampaignSim _sim;
        private Grid _root;
        private Canvas _lines;
        private MapPanel _labels;
        private readonly List<(BakedLine Line, bool Fleet)> _drawn = new List<(BakedLine, bool)>();
        private bool _built, _faded;
        private double _ppd = double.NaN;
        // (The fleet areas: the wash's texture, the names' panel.)
        private MapPanel _fleetNames;
        private Texture2D _texture;
        private bool _namesBuilt, _failed;
        private double _namesPpd = double.NaN;
        // ((Globe map, package 4) The wash on.)
        private bool _shownAreas;

        public SectorLayer(CampaignSim sim) => _sim = sim;

        public bool Hidden { get; set; }

        private MapBase Map => _labels?.ParentMap;

        public void Attach()
        {
            if (_sim.State.Sectors == null)
                return;
            _lines = new Canvas { IsHitTestVisible = false };
            _labels = MapBinding.Bind(new MapPanel { IsHitTestVisible = false });
            _root = new Grid { IsHitTestVisible = false, Visibility = Visibility.Collapsed };
            _root.Children.Add(_lines);
            _root.Children.Add(_labels);
            _fleetNames = MapBinding.Bind(new MapPanel { IsHitTestVisible = false, Visibility = Visibility.Collapsed });
            MapViewModel map = Singleton<CampaignViewModel>.Instance.Map.Map;
            CampaignMapViewModel campaignMap = map.ForegroundElements.OfType<CampaignMapViewModel>().FirstOrDefault();
            int index = campaignMap != null ? map.ForegroundElements.IndexOf(campaignMap) : 0;
            map.ForegroundElements.Insert(Math.Max(0, index), _root);
            map.ForegroundElements.Insert(Math.Max(0, index) + 1, _fleetNames);
            _built = false;
        }

        public void Detach()
        {
            if (Singleton<CampaignViewModel>.InstanceExists() && Singleton<CampaignViewModel>.Instance.Map?.Map is MapViewModel map)
            {
                if (_root != null)
                    map.ForegroundElements.Remove(_root);
                if (_fleetNames != null)
                    map.ForegroundElements.Remove(_fleetNames);
            }
            ReleaseTint();
            _root = null;
            _labels = null;
            _lines = null;
            _fleetNames = null;
            _drawn.Clear();
            _built = _namesBuilt = _faded = _shownAreas = false;
            _ppd = _namesPpd = double.NaN;
        }

        // A few times a second: shown or hidden by the option, made the first time it is shown, faded by the zoom.
        public void Refresh()
        {
            if (_root == null)
                return;
            MapBase map = Map;
            // ((Globe map, package 3) The border lines are the game's own (GlobeLines' "sector" group); (package 4) the wash draped
            // (RefreshAreas, GlobeDrape.FleetAreas), the names following the globe.)
            bool areas = Game.Session.ModOptions.Current.ShowFleetAreas && !Hidden && map != null && _sim.State.Sectors != null;
            RefreshAreas(map, areas);
            if (!Game.Session.ModOptions.Current.ShowSectors || Hidden || map == null || _sim.State.Sectors == null)
            {
                if (_root.Visibility != Visibility.Collapsed)
                    GlobeLines.Restyle(GlobeLines.Sectors);
                _root.Visibility = Visibility.Collapsed;
                return;
            }
            if (!_built)
                Build(map);
            if (_faded != areas)
            {
                _faded = areas;
                foreach (var (line, fleet) in _drawn)
                    line.Stroke = fleet ? (areas ? FadedFleetBrush : FleetBrush) : (areas ? FadedSectorBrush : SectorBrush);
            }
            // ((Globe map, package 3, second part; question 6, A) The lines fade by the settled zoom step (GlobeLines.FadePpd), their group
            // handed over again when the opacity changes: once after a zoom.)
            double ppd = GlobeLines.FadePpd(map, Math.Abs(map.ViewTransform.MapToViewMatrix.M11) * MetresPerDegree);
            if (ppd != _ppd)
            {
                _ppd = ppd;
                float opacity = (float)Ramp(ppd, GonePpd, FullPpd);
                if (opacity != _lines.Opacity)
                    GlobeLines.Restyle(GlobeLines.Sectors);
                _lines.Opacity = opacity;
                _labels.Opacity = (float)Ramp(ppd, NameGonePpd, NameFullPpd);
            }
            // ((Merge of packages 3 and 4) The names' panel collapsed while faded out, so it is not arranged at opacity 0 on every pan.)
            Visibility labels = _labels.Opacity > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (_labels.Visibility != labels)
                _labels.Visibility = labels;
            Visibility shown = _lines.Opacity > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (_root.Visibility != shown)
            {
                _root.Visibility = shown;
                // ((Globe map, package 3) Its globe group told once, shown or hidden.)
                GlobeLines.Restyle(GlobeLines.Sectors);
            }
        }

        // (The fleet areas: the wash made and shown, or hidden and its texture let go; the names faded by the zoom.)
        private void RefreshAreas(MapBase map, bool shown)
        {
            if (_fleetNames == null || _failed)
                return;
            if (!shown)
            {
                if (_shownAreas)
                {
                    _shownAreas = false;
                    _fleetNames.Visibility = Visibility.Collapsed;
                    ReleaseTint();
                }
                return;
            }
            try
            {
                SectorMap sectors = _sim.State.Sectors;
                // ((Globe map, package 4; the fleet areas a painted wash, as before) The wash draped on the sphere over
                // the land tint, under the fog (GlobeDrape.FleetAreas), its pixels straight. (With the fleet drape
                // switched off: no texture made, nothing would show it.)
                if (_texture == null && GlobeDrape.FleetAreasDraped)
                {
                    _texture = new Texture2D(sectors.Cols, sectors.Rows, TextureFormat.RGBA32, false)
                    {
                        filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp, name = "DCM fleet areas", hideFlags = HideFlags.HideAndDontSave,
                    };
                    _texture.SetPixelData(FleetAreas.Pixels(_sim.State.Definition, sectors), 0);
                    _texture.Apply(false, makeNoLongerReadable: true);
                }
                if (!_namesBuilt)
                    BuildNames(map);
                var (s, n, w, e) = FleetAreas.Bounds(sectors);
                GlobeDrape.FleetAreas(_texture, GlobeDrape.FleetAreasDraped, s, n, w, e);
                _shownAreas = true;
                double ppd = Math.Abs(map.ViewTransform.MapToViewMatrix.M11) * MetresPerDegree;
                if (ppd != _namesPpd)
                {
                    _namesPpd = ppd;
                    _fleetNames.Opacity = (float)(1 - Ramp(ppd, FleetNameFullPpd, FleetNameGonePpd));
                }
                Visibility names = _fleetNames.Opacity > 0 ? Visibility.Visible : Visibility.Collapsed;
                if (_fleetNames.Visibility != names)
                    _fleetNames.Visibility = names;
            }
            catch (Exception e)
            {
                _failed = true;
                _fleetNames.Visibility = Visibility.Collapsed;
                ReleaseTint();
                Plugin.Log.LogError($"Fleet areas: switched off after an error (no fleet colours or names): {e}");
            }
        }

        // Each fleet's name at its widest open sea, in a light shade of its colour, big spaced capitals.
        private void BuildNames(MapBase map)
        {
            _namesBuilt = true;
            _fleetNames.Children.Clear();
            CampaignDefinition definition = _sim.State.Definition;
            SectorMap sectors = _sim.State.Sectors;
            List<string> fleets = FleetAreas.Fleets(definition, sectors);
            Dictionary<string, GeoPoint> points = FleetAreas.NamePoints(definition, sectors);
            for (int f = 0; f < fleets.Count; f++)
            {
                if (!points.TryGetValue(fleets[f], out GeoPoint at))
                    continue;
                FleetDefinition fleet = definition.fleets?.FirstOrDefault(x => x.id == fleets[f]);
                var (r, g, b) = FleetAreas.NameColour(f);
                TextBlock label = MapLabels.Sized(new TextBlock
                {
                    Text = (fleet?.name ?? fleets[f]).ToUpperInvariant(), FontWeight = FontWeight.Medium, CharacterSpacing = 280,
                    Foreground = new SolidColorBrush(Color.FromArgb(225, r, g, b)), Stroke = Halo, StrokeThickness = 3f, IsHitTestVisible = false,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                }, FleetNameSize);
                MapPanel.SetLocation(label, GameGeo.Location(new GeoPoint(at.Lat, GeoPoint.Lon180(at.Lon))));
                _fleetNames.Children.Add(label);
            }
        }

        private void ReleaseTint()
        {
            // ((Globe map, package 4) The globe's drape lets go of the texture before it is destroyed.)
            GlobeDrape.FleetAreas(null, false, 0, 0, 0, 0);
            if (_texture != null)
                UnityEngine.Object.Destroy(_texture);
            _texture = null;
        }

        // 0 at `gone` and below, 1 at `full` and above, in MapLabelFade's steps between.
        private static double Ramp(double ppd, double gone, double full) =>
            double.IsNaN(ppd) || ppd >= full ? 1 : ppd <= gone ? 0 : Math.Round((ppd - gone) / (full - gone) / MapLabelFade.Step) * MapLabelFade.Step;

        private void Build(MapBase map)
        {
            _built = true;
            _lines.Children.Clear();
            _labels.Children.Clear();
            _drawn.Clear();
            _faded = false;
            SectorMap sectors = _sim.State.Sectors;
            CampaignDefinition definition = _sim.State.Definition;
            var fleetOf = definition.sectors.ToDictionary(s => s.id, s => s.fleet);
            foreach (LandBorders.Line line in SectorMap.BordersOf(sectors).All)
            {
                if (line.Lat.Length < 2)
                    continue;
                bool fleetBorder = fleetOf.TryGetValue(line.A ?? "", out string a) && fleetOf.TryGetValue(line.B ?? "", out string b) && a != b;
                var drawn = MapBinding.Bind(new BakedLine
                {
                    Stroke = fleetBorder ? FleetBrush : SectorBrush, StrokeThickness = fleetBorder ? 1.6f : 1f, IsHitTestVisible = false,
                    StrokeDashArray = fleetBorder ? null : "6 4", Locations = Along(line), GlobeGroup = GlobeLines.Sectors,
                });
                drawn.ParentMap = map;
                _lines.Children.Add(drawn);
                _drawn.Add((drawn, fleetBorder));
            }
            for (int i = 0; i < sectors.SectorIds.Length; i++)
            {
                SectorDefinition sector = definition.sectors.FirstOrDefault(s => s.id == sectors.SectorIds[i]);
                if (sector == null)
                    continue;
                // ((Rework M1f-3) At the Options' map label size: MapLabels.)
                TextBlock label = MapLabels.Sized(new TextBlock
                {
                    Text = sector.name.ToUpperInvariant(), Foreground = Text, Stroke = Halo, StrokeThickness = 2.5f, IsHitTestVisible = false,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                }, (float)MapLabelSet.SectorSize);
                MapPanel.SetLocation(label, GameGeo.Location(new GeoPoint(sectors.Labels[i].Lat, GeoPoint.Lon180(sectors.Labels[i].Lon))));
                _labels.Children.Add(label);
            }
        }

        // A border's points from its first on, in continuous longitudes from the map's own (no jump at the date line).
        private static List<GeoPosition> Along(LandBorders.Line line)
        {
            double lon = GeoPoint.Lon180(line.Lon[0]);
            var list = new List<GeoPosition>(line.Lat.Length) { GameGeo.Unwrapped(line.Lat[0], lon) };
            for (int i = 1; i < line.Lat.Length; i++)
            {
                lon += line.Lon[i] - line.Lon[i - 1];
                list.Add(GameGeo.Unwrapped(line.Lat[i], lon));
            }
            if (line.Closed)
                list.Add(list[0]);
            return list;
        }
    }
}
