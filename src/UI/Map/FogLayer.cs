using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using Noesis;
using SeaPower;
using SeapowerUI.ViewModels;
using UnityEngine;
using GeoBounds = DynamicCampaignMod.Core.Data.GeoBounds;
using TextureFormat = UnityEngine.TextureFormat;
using MapPanel = MapControl.MapPanel;

namespace DynamicCampaignMod.UI.Map
{
    // The fog of war drawn on the map, as Victory at Sea does: the theatre darkened except where our sensors reach.
    // Within a sensor's surface range (ships, submarines, flights, bases: Detection.SensorsOf) the sea is clear;
    // within its air-search range only, half clear (aircraft would be seen there, not ships); beyond, fogged. The land of
    // our side's home countries (campaign.json territories) is always clear (HomeLand). One
    // texture over the theatre, CellDeg a pixel (a lat/lon grid), soft at the edges, draped on the globe under the bases and units
    // (GlobeDrape; with the world beyond the theatre). Redrawn at most every RedrawSeconds of real time, and only when a sensor has moved.
    //
    // (H TEST 1, K1: land fog follows the front) With the land war on (a land map), the land's shade comes from the
    // cells, not the sensors' circles: each fog pixel's land in cells (sampled 3 x 3 on the land map's raster, once: LandShares) takes its
    // most common cell's sight (Core/Sim/Fronts/FrontFog, the rule the division counters follow: ours clear, the enemy's clear in the band
    // two cells deep behind the line and where our aircraft and ships at sea see, else fogged); land of no cell (neutral, an islet: no
    // sight inside Switzerland or Mongolia) fogged but under our recce's circles; the sea as before, by the
    // sensors. Redrawn also when cells change hands or the recce moves. (The shares: Core/Sim/Fronts/FrontFog.Shares, measured in tests.)
    internal sealed class FogLayer
    {
        private const double CellDeg = 0.2, RedrawSeconds = 0.5;
        private const byte FogAlpha = 120;
        private const int Samples = 3;
        private static readonly Color32 FogColour = new Color32(8, 14, 26, 255);

        private readonly CampaignSim _sim;
        private Texture2D _texture;
        private Color32[] _pixels;
        // (The cover itself, worked out again only round the sensors that changed: Core/Intel/FogCover.)
        private FogCover _fog;
        public double LandSharesMs;
        private int _width, _height;
        private double _south, _west;
        private float _nextRedraw;
        private long _signature;
        private bool _signed;
        // (Each pixel's cover as last drawn, and whether the texture has been drawn at all; a changed rectangle goes to
        // the GPU alone (a small staging texture copied across, as TintLayer; one per size step, Upload), where the GPU can copy textures.)
        private float[] _drawnCover;
        private bool _drawn, _partial;
        private readonly Dictionary<long, (Texture2D Texture, Color32[] Pixels)> _staging = new Dictionary<long, (Texture2D, Color32[])>();

        public FogLayer(CampaignSim sim) => _sim = sim;

        public bool Hidden { get; set; }

        public void Attach()
        {
            GeoBounds bounds = _sim.State.Definition.bounds;
            _south = bounds.latMin;
            _west = bounds.lonMin;
            _width = (int)Math.Ceiling((bounds.lonMax - bounds.lonMin) / CellDeg);
            _height = (int)Math.Ceiling((bounds.latMax - bounds.latMin) / CellDeg);
            _texture = new Texture2D(_width, _height, TextureFormat.RGBA32, false) { filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
            _pixels = new Color32[_width * _height];
            _drawnCover = new float[_width * _height];
            _drawn = false;
            _partial = SystemInfo.copyTextureSupport != UnityEngine.Rendering.CopyTextureSupport.None;
            float[] home = HomeLand();
            _fog = _sim.Fronts?.On == true ? LandShares(home) : new FogCover(_south, _west, _width, _height, CellDeg, home);
            _signed = false;
        }

        public void Detach()
        {
            // ((Globe map, package 2) The globe's drape lets go of the texture before it is destroyed.)
            GlobeDrape.Fog(null, false, 0, 0, 0, 0);
            if (_texture != null)
                UnityEngine.Object.Destroy(_texture);
            DropStaging();
            _texture = null;
            // ((Package 5) And the cover: a next screen's attach that fails half-way must not pair the old cover with its texture.)
            _fog = null;
        }

        public void Refresh()
        {
            // (Not attached, detached, or its cover not made: HomeLand or LandShares threw in Attach.)
            if (_texture == null || _fog == null)
                return;
            // (The fog can be switched off and on during the campaign: the test menu.)
            bool shown = !Hidden && _sim.State.Definition.fogOfWar;
            // ((Globe map, package 2) Draped on the sphere (GlobeDrape), handed over once drawn; the drape does nothing unless it
            // changed.)
            GlobeDrape.Fog(_drawn ? _texture : null, shown, _south, _south + _height * CellDeg, _west, _west + _width * CellDeg);
            if (!shown || Time.realtimeSinceStartup < _nextRedraw)
                return;
            _nextRedraw = Time.realtimeSinceStartup + (float)RedrawSeconds;
            List<(GeoPoint Position, SensorProfile Sensors)> sensors = _sim.Detection.SensorsOf(_sim.State.PlayerSideId);
            // (Compared as a number, to the same tenth of a degree and whole nm (a formatted string twice a second
            // before), the submarines' range too (it clears the sea as the surface one does: Draw).)
            long signature = sensors.Count;
            unchecked
            {
                foreach (var (p, s) in sensors)
                {
                    signature = signature * 31 + Tenths(p.Lat);
                    signature = signature * 31 + Tenths(p.Lon);
                    signature = signature * 31 + Whole(s.SurfaceNm);
                    signature = signature * 31 + Whole(s.AirNm);
                    signature = signature * 31 + Whole(s.SubsurfaceNm);
                }
            }
            // ((H TEST 1, K1) The land's sight: the cells' holders and the recce.)
            List<(GeoPoint At, double Nm)> recce = null;
            if (_fog.HasLand)
            {
                recce = _sim.Detection.RecceOf(_sim.State.PlayerSideId);
                unchecked
                {
                    signature = signature * 31 + _sim.Fronts.OwnerVersion;
                    signature = signature * 31 + recce.Count;
                    foreach (var (p, nm) in recce)
                        signature = ((signature * 31 + Tenths(p.Lat)) * 31 + Tenths(p.Lon)) * 31 + Whole(nm);
                }
            }
            if (_signed && signature == _signature)
                return;
            (_signature, _signed) = (signature, true);
            Draw(sensors, recce);
            // ((Globe map, package 2) The first picture draped at once, not a tick late.)
            GlobeDrape.Fog(_drawn ? _texture : null, shown, _south, _south + _height * CellDeg, _west, _west + _width * CellDeg);
        }

        private static long Tenths(double v) => (long)Math.Round(v * 10, MidpointRounding.AwayFromZero);

        private static long Whole(double v) => (long)Math.Round(v, MidpointRounding.AwayFromZero);

        // ((H TEST 1, K1) The land war on: the land by its cells' sight; land of no cell, neutral, only where our
        // recce sees (never the bases' radars), our home's (an islet of ours: HomeLand) clear as before; the sea's share by the sensors.
        // (The cover worked out again only in the box round what changed (FogCover: the sensors, the recce, the cells
        // whose sight changed; the whole picture when a cell changed hands); in it, only the pixels whose cover changed are coloured again, and only their rectangle
        // goes to the GPU: the same picture as a whole redraw.)
        private void Draw(List<(GeoPoint Position, SensorProfile Sensors)> sensors, List<(GeoPoint At, double Nm)> recce)
        {
            if (!_fog.Update(sensors, _sim.Fronts, _sim.State.PlayerSideId, recce) && _drawn)
                return;
            int x0 = _fog.X0, y0 = _fog.Y0, x1 = _fog.X1, y1 = _fog.Y1;
            if (!_drawn)
                (x0, y0, x1, y1) = (0, 0, _width - 1, _height - 1);
            float[] covers = _fog.Cover;
            int cx0 = _width, cy0 = _height, cx1 = -1, cy1 = -1;
            for (int y = y0; y <= y1; y++)
                for (int x = x0; x <= x1; x++)
                {
                    int i = y * _width + x;
                    float cover = covers[i];
                    if (_drawn && cover == _drawnCover[i])
                        continue;
                    _drawnCover[i] = cover;
                    (cx0, cy0, cx1, cy1) = (Math.Min(cx0, x), Math.Min(cy0, y), Math.Max(cx1, x), Math.Max(cy1, y));
                    // ((Globe map, package 2) Straight alpha: the globe's drape blends by the alpha itself, Core/Geo/DrapeAlpha.)
                    float a = FogAlpha / 255f * (1 - cover);
                    var (r, g, b, alpha) = DrapeAlpha.Bytes(DrapeAlpha.Packed(FogColour.r, FogColour.g, FogColour.b, a));
                    _pixels[i] = new Color32(r, g, b, alpha);
                }
            bool first = !_drawn;
            _drawn = true;
            if (!first && cx1 < cx0)
                return;
            int w = cx1 - cx0 + 1, h = cy1 - cy0 + 1;
            if (first || !_partial || 2L * w * h >= (long)_width * _height)
            {
                _texture.SetPixels32(_pixels);
                _texture.Apply(false);
            }
            else
                Upload(cx0, cy0, w, h);
            // ((Globe map, package 5) Only the texture changed (the drape keeps it): a still globe rendered again (GlobeIdle).)
            GlobeIdle.Wake(GlobeIdle.Fog);
        }

        // A rectangle of the picture (x, y from the south) put on the GPU: into a staging texture of about its size, then copied across.
        // (Apply sends a staging texture whole, so one grown to the largest rectangle yet would send that much every time: one per
        // size step instead (16, 24, 32, 48, 64...: at most half as large again each way), a few kept.)
        private void Upload(int x, int y, int w, int h)
        {
            int sw = StagingStep(w, _width), sh = StagingStep(h, _height);
            long key = (long)sw << 32 | (uint)sh;
            if (!_staging.TryGetValue(key, out var staging))
            {
                if (_staging.Count >= MaxStaging)
                    DropStaging();
                staging = (new Texture2D(sw, sh, TextureFormat.RGBA32, false) { name = "DCM fog (staging)", hideFlags = HideFlags.HideAndDontSave },
                           new Color32[sw * sh]);
                _staging[key] = staging;
            }
            for (int row = 0; row < h; row++)
                Array.Copy(_pixels, (y + row) * _width + x, staging.Pixels, row * sw, w);
            staging.Texture.SetPixels32(staging.Pixels);
            staging.Texture.Apply(false);
            Graphics.CopyTexture(staging.Texture, 0, 0, 0, 0, w, h, _texture, 0, 0, x, y);
        }

        private const int MaxStaging = 12;

        // The size step at or above `n` (16, 24, 32, 48, 64, 96...), no larger than the picture's `max`.
        private static int StagingStep(int n, int max)
        {
            int step = 16;
            while (step < n)
                step = (step & (step - 1)) == 0 ? step + step / 2 : step / 3 * 4;
            return Math.Min(step, max);
        }

        private void DropStaging()
        {
            foreach (var staging in _staging.Values)
                UnityEngine.Object.Destroy(staging.Texture);
            _staging.Clear();
        }

        // The land of our side's home countries, pixel by pixel (1 clear, 0 not): inside one of its territories and land by
        // the terrain, so the coast is the game's. Worked out once, when the map opens.
        private float[] HomeLand()
        {
            var home = new float[_width * _height];
            CampaignDefinition definition = _sim.State.Definition;
            string side = _sim.State.PlayerSideId;
            for (int y = 0; y < _height; y++)
            {
                double lat = _south + (y + 0.5) * CellDeg;
                for (int x = 0; x < _width; x++)
                {
                    double lon = _west + (x + 0.5) * CellDeg;
                    if (!_sim.Nav.IsWater(new GeoPoint(lat, lon)) && definition.IsHomeOf(side, lat, lon))
                        home[y * _width + x] = 1;
                }
            }
            return home;
        }

        // ((H TEST 1, K1) Once, as the map opens: each fog pixel's land, sampled Samples x Samples on the land map's raster: its most common
        // cell, its share in cells, its share of land in no cell (by the terrain, as HomeLand). Row 0 the south edge.
        private FogCover LandShares(float[] home)
        {
            var timer = System.Diagnostics.Stopwatch.StartNew();
            var (cellOf, cellShare, freeLand) = FrontFog.Shares(_sim.Fronts.Map, _south, _west, _width, _height, CellDeg, Samples,
                                                                (lat, lon) => _sim.Nav.IsWater(new GeoPoint(lat, lon)));
            LandSharesMs = timer.Elapsed.TotalMilliseconds;
            Plugin.Log.LogInfo($"Fog of war: the land from the land war's cells ({_width} x {_height} pixels, {Samples * Samples} samples each) in {LandSharesMs:0} ms.");
            return new FogCover(_south, _west, _width, _height, CellDeg, home, cellOf, cellShare, freeLand);
        }
    }
}
