using System;
using DynamicCampaignMod.Core.Geo;
using MapControl;
using UnityEngine;
using UnityEngine.Rendering;
using GeoBounds = DynamicCampaignMod.Core.Data.GeoBounds;
using MapCamera = SeaPower.LiveMap.MapCamera;
using UCamera = UnityEngine.Camera;
using UColor = UnityEngine.Color;
using UMaterial = UnityEngine.Material;
using UMesh = UnityEngine.Mesh;

namespace DynamicCampaignMod.UI.Map
{
    // ((Globe map, package 2: outside the theatre darkened, with the edge line; the fog of war and the land tint back on the
    // map; the campaign map must never chug) Our textures and the theatre's frame laid on the game's globe, inside the game's own terrain camera:
    // one part of the MapInstance (after MapTerrainBackground, whose camera then exists), one CommandBuffer on that camera (MapCamera draws its
    // terrain the same way: globe_cb), recorded once and again only when a layer is switched or gets a new texture object. The camera renders it
    // every frame inside its own Render; a pan only moves the game's camera about the fixed sphere (MapCamera.ChangeBounds): ours costs nothing
    // per frame or per pan (Poll is empty on purpose). A fog change is only the texture's own upload (FogLayer keeps one Texture2D for its life,
    // the material holding it); the land tint's texture is let go and made again when it is switched off and on (TintLayer.Release), and each
    // time TintLayer hands the new one over (Tint), which records the buffer again: once, never per frame.
    // Drawn in order: the land tint, the fog (Unlit/Transparent, straight alpha: the layers write straight pixels for the globe, Core/Geo/
    // DrapeAlpha), the frame (Hidden/Internal-Colored, vertex colours, back faces culled: the flat map's edge colours, look F,
    // the beyond, the 2.3 degree shadow), then the camera texture's alpha put back to 1 (straight blending lowers it; Noesis composites that
    // texture). Under the game's lines and every map element of ours. The hairline is the game's own line (GlobeOutline, on its geometry overlay): a
    // line list here would never be culled and the camera has no depth buffer. The edge's degree figures are
    // not drawn (the game's latitude/longitude lines stay).
    // ((Globe map, package 4) Two more textures, the same way: the fleets' wash (SectorLayer; a painted wash, as
    // before) between the land tint and the fog, the weather's colour image (WeatherMapLayer) after the fog: the land tint, the fleet areas,
    // the fog, the weather, then the frame. WeatherDraped and FleetAreasDraped off: those two not drawn on the globe.) ((With package 3)
    // The front line's glow (FrontGlow) between the weather and the frame: land tint, fleet areas, fog, weather, front glow, frame, alpha.)
    // THE SWITCHES (one can only tell by looking; the log says which is in use): Mode A, after the opaque pass; B, at the end of the
    // camera's render; C, ordinary mesh renderers on the map layer (19) under the map's root. FlipWinding if the draped things show the far side
    // or nothing at all. RestoreAlpha off if the terrain looks different under the drape. SceneFogOff if the log says "scene fog ON" and the fog
    // and tint look faded. HairlineByGame off: the hairline as a thin ribbon in this mesh. DarkenByGame on: the outside darkened by the game's
    // inverted polygon instead (GlobeOutline; no inner shadow). (The layers' pixels are straight, Core/Geo/DrapeAlpha: seen right in the
    // first look at package 2; the premultiplied form went with the flat map in package 5.) AtRoot off if the drape sits offset
    // from the coasts. ClearDepth off if pieces of the fog or tint ever went missing after it was added.
    internal sealed class GlobeDrape : IMapComponent
    {
        internal enum DrapeMode { AfterOpaque, AfterEverything, Renderers }
        private const DrapeMode Mode = DrapeMode.AfterOpaque;
        // (AtRoot: drawn with the map root's matrix, the game's own sphere's; false: the identity, if the root were ever moved off the origin.)
        // ((Package 2) ClearDepth: the depth (never the colour) cleared at the start of our buffer. The map camera's own
        // texture has no depth (MapCamera.CreateTexture: depth 0), but it is left with Unity's allowMSAA/allowHDR (MapCamera.Start sets neither),
        // so Unity may render it through a temporary target that has one; Unlit/Transparent tests depth (LEqual, fixed in the shader), and terrain
        // depth there could cut pieces out of the fog and tint. Cleared after the terrain is drawn (its colour untouched), before ours, and
        // nothing of the game's is drawn on this camera after us that needs the terrain's depth (its two buffers both run BeforeForwardOpaque;
        // the clear is a colour, no skybox; no renderer on layer 19 in modes A and B): with no depth buffer it does nothing. Our materials
        // write no depth (Unlit/Transparent: ZWrite Off; ours: _ZWrite 0).)
        private const bool FlipWinding = false, RestoreAlpha = true, SceneFogOff = false, AtRoot = true, ClearDepth = true;
        // (Read by GlobeMap, which makes the game's overlay: the outline is one of its sources.)
        internal const bool HairlineByGame = true, DarkenByGame = false;
        // ((Globe map, package 4)Read by WeatherMapLayer: the weather's colour image draped here, after the fog, before the frame;
        // false, the fallback: no weather colours on the globe at all (its marks, storms and readout stay).)
        internal const bool WeatherDraped = true;
        // ((Globe map, package 4; the fleet areas: a painted wash, as before) Read by SectorLayer: the fleets' wash
        // draped here, over the land tint, under the fog; false, the fallback: no fleet colours on the globe (their names stay).)
        internal const bool FleetAreasDraped = true;
        // (One error line from the drape for the screen, never a flood, and never thrown into the layers that call it.)
        private static bool _complained;
        private const double StepDeg = 1, AlphaStepDeg = 2, ShadowDegrees = 2.3, HairlineRibbonDeg = 0.06;
        // (The edge's look F)
        private static readonly Color32 Beyond = new Color32(9, 12, 19, 140), Hairline = new Color32(0xC8, 0xD0, 0xD8, 115);
        private static readonly Color32 ShadowDark = new Color32(0, 0, 0, 87), ShadowClear = new Color32(0, 0, 0, 0);

        private static GlobeDrape _current;
        // What FogLayer and TintLayer asked for, kept while no globe is up (they tick before it is made).
        private static Texture2D _fogTexture, _tintTexture;
        private static bool _fogShown, _tintShown;
        private static (double S, double N, double W, double E) _fogBox, _tintBox;
        // ((Globe map, package 4)The same for the weather's image (WeatherMapLayer) and the fleets' wash (SectorLayer).)
        private static Texture2D _weatherTexture, _fleetTexture;
        private static bool _weatherShown, _fleetShown;
        private static (double S, double N, double W, double E) _weatherBox, _fleetBox;

        private readonly GeoBounds _theatre;
        // The frame's parts this drape draws: the darkening and shadow unless the game's polygon does it; the hairline ribbon only when the game's
        // line renderer does not stroke it (GlobeMap: no overlay, or HairlineByGame off).
        private readonly bool _darken, _hairline;
        private MapInstance _instance;
        private UCamera _camera;
        private GameObject _root;
        private CommandBuffer _buffer;
        private UMaterial _fogMaterial, _tintMaterial, _frameMaterial, _alphaMaterial;
        private UMesh _fogMesh, _tintMesh, _frameMesh, _sphereMesh;
        private (double S, double N, double W, double E) _fogMeshBox, _tintMeshBox;
        private MeshRenderer _fogRenderer, _tintRenderer, _frameRenderer, _alphaRenderer;
        // ((Globe map, package 4) The weather's and the fleets' slots.)
        private UMaterial _weatherMaterial, _fleetMaterial;
        private UMesh _weatherMesh, _fleetMesh;
        private (double S, double N, double W, double E) _weatherMeshBox, _fleetMeshBox;
        private MeshRenderer _weatherRenderer, _fleetRenderer;
        private bool _linear;

        public GlobeDrape(GeoBounds theatre, bool darken, bool hairline)
        {
            _theatre = theatre;
            _darken = darken;
            _hairline = hairline;
        }

        // (FogLayer.Refresh, a few times a second) The fog's texture and its box (the theatre's longitudes); nothing happens unless it changed.
        internal static void Fog(Texture2D texture, bool shown, double south, double north, double west, double east)
        {
            shown &= texture != null;
            var box = (south, north, west, east);
            if (texture == _fogTexture && shown == _fogShown && (!shown || box == _fogBox))
                return;
            (_fogTexture, _fogShown) = (texture, shown);
            if (shown)
                _fogBox = box;
            // (The material lets go of a texture at once, whether a world is built or not.)
            try
            {
                if (!shown && _current?._fogMaterial != null)
                    _current._fogMaterial.mainTexture = null;
            }
            catch (Exception e)
            {
                Complain("the fog's texture not let go", e);
            }
            _current?.Changed();
        }

        // ((Package 2) A throw from the drape is the drape's: logged once, the fog and the tint layers (which call in
        // from their own try blocks: the tint's catch switches it off for the screen) left alone.)
        private static void Complain(string what, Exception e)
        {
            if (_complained)
                return;
            _complained = true;
            Plugin.Log.LogError($"Globe drape: {what}; the globe's fog, land tint or edge may be wrong until the next screen: {e}");
        }

        // (TintLayer.Refresh) The same for the land tint. Called with null BEFORE its texture is destroyed: never drawn with a dead texture.
        internal static void Tint(Texture2D texture, bool shown, double south, double north, double west, double east)
        {
            shown &= texture != null;
            var box = (south, north, west, east);
            if (texture == _tintTexture && shown == _tintShown && (!shown || box == _tintBox))
                return;
            (_tintTexture, _tintShown) = (texture, shown);
            if (shown)
                _tintBox = box;
            try
            {
                if (!shown && _current?._tintMaterial != null)
                    _current._tintMaterial.mainTexture = null;
            }
            catch (Exception e)
            {
                Complain("the land tint's texture not let go", e);
            }
            _current?.Changed();
        }

        // ((Globe map, package 3, second part; the front line plus a soft glow) The front line's glow, a mesh of
        // ribbons GlobeFront makes when the line changes (SphereGrid.LineRibbon: kinds 2 x side + 1 at the line, 2 x side at its outer edge),
        // coloured by `colours` (straight alpha, sRGB bytes) and drawn with the frame's vertex-colour material. Drawn after the fog: the flat
        // map's front line, glow and all, lay over the fog, so on the globe the glow is not dimmed by it either; before the frame (the darkening outside the theatre). `keep`: only shown or hidden, the mesh kept.
        // Recorded again only then (never per frame).
        private static SphereMesh _glowWanted;
        private static Color32[] _glowColours;
        private static bool _glowShown;
        private static int _glowVersion;
        private UMesh _glowMesh;
        private int _glowMeshVersion = -1;

        internal static void FrontGlow(SphereMesh mesh, Color32[] colours, bool shown, bool keep = false)
        {
            if (!keep)
            {
                (_glowWanted, _glowColours) = (mesh, colours);
                _glowVersion++;
            }
            else if (shown == _glowShown)
                return;
            _glowShown = shown && _glowWanted != null;
            _current?.Changed();
        }

        // (Changed) The glow's mesh made again when GlobeFront handed a new one; its colours made linear when the game renders in linear space.
        private void GlowMesh()
        {
            if (_glowMeshVersion == _glowVersion)
                return;
            _glowMeshVersion = _glowVersion;
            if (_glowMesh != null)
                UnityEngine.Object.Destroy(_glowMesh);
            _glowMesh = null;
            if (_glowWanted == null || _glowWanted.VertexCount == 0 || _glowColours == null)
                return;
            Color32[] colours = _glowColours;
            _glowMesh = ToMesh(_glowWanted, "DCM globe front glow", kind => kind < colours.Length ? Lin(colours[kind]) : new Color32(0, 0, 0, 0));
        }

        // ((Globe map, package 4)WeatherMapLayer, only when its shown state or texture changes (opening or closing the weather
        // panel; never per frame: a new frame's upload goes into the same texture). Called with null BEFORE its texture is destroyed.)
        internal static void Weather(Texture2D texture, bool shown, double south, double north, double west, double east)
        {
            shown &= texture != null;
            var box = (south, north, west, east);
            if (texture == _weatherTexture && shown == _weatherShown && (!shown || box == _weatherBox))
                return;
            (_weatherTexture, _weatherShown) = (texture, shown);
            if (shown)
                _weatherBox = box;
            try
            {
                if (!shown && _current?._weatherMaterial != null)
                    _current._weatherMaterial.mainTexture = null;
            }
            catch (Exception e)
            {
                Complain("the weather's texture not let go", e);
            }
            _current?.Changed();
        }

        // ((Globe map, package 4; a painted wash, as before) SectorLayer, when the LAYERS toggle "Fleet areas" makes
        // or lets go of its texture. Called with null BEFORE the texture is destroyed. Straight pixels (Core/Sim/FleetAreas.Pixels).)
        internal static void FleetAreas(Texture2D texture, bool shown, double south, double north, double west, double east)
        {
            shown &= texture != null;
            var box = (south, north, west, east);
            if (texture == _fleetTexture && shown == _fleetShown && (!shown || box == _fleetBox))
                return;
            (_fleetTexture, _fleetShown) = (texture, shown);
            if (shown)
                _fleetBox = box;
            try
            {
                if (!shown && _current?._fleetMaterial != null)
                    _current._fleetMaterial.mainTexture = null;
            }
            catch (Exception e)
            {
                Complain("the fleet areas' texture not let go", e);
            }
            _current?.Changed();
        }

        void IMapComponent.Bind(MapInstance instance)
        {
            if (_instance != null)
                throw new InvalidOperationException("A map component belongs to one instance.");
            _instance = instance;
            _current = this;
            _complained = false;
        }

        // The world built (and again after a release): the camera found, the buffer on it, what the layers asked for recorded.
        void IMapComponent.Build(in MapWorldContext world)
        {
            _root = world.Root;
            // (GetComponent, NEVER MapCamera.RenderCamera: that is null until MapCamera.Start, which has not run yet here
            // (MapTerrainBackground.Build only adds the component to a GameObject made with a Camera). Adding our buffer before Start is safe:
            // Start removes none. Until Start the Camera has Unity's defaults; a one-frame flash of the drape on the screen would be that.)
            MapCamera mapCamera = _instance.Find<MapTerrainBackground>()?.Camera;
            _camera = mapCamera != null ? mapCamera.GetComponent<UCamera>() : null;
            if (_camera == null)
            {
                Plugin.Log.LogError("Globe drape: the game's terrain gave no map camera; the fog, the land tint and the theatre's edge are not drawn on the globe.");
                return;
            }
            try
            {
                var (textured, coloured) = MakeOnce();
                if (Mode != DrapeMode.Renderers)
                {
                    _buffer = new CommandBuffer { name = "DCM globe drape" };
                    _camera.AddCommandBuffer(Event, _buffer);
                }
                string mode = Mode == DrapeMode.AfterOpaque ? "mode A, one command buffer on the game's map camera after its terrain (CameraEvent.AfterForwardOpaque)"
                            : Mode == DrapeMode.AfterEverything ? "mode B, one command buffer on the game's map camera at the end of its render (CameraEvent.AfterEverything)"
                            : $"mode C, mesh renderers on the map camera's layer {MapCamera.MapLayer} under the map's root, front glow not drawn";
                string edge = (_darken ? "darkening and shadow here" : "darkening by the game's inverted polygon")
                              + (_hairline ? ", hairline as a ribbon here" : ", hairline by the game's line renderer");
                // (This line first, then the layers' "draped" lines (Changed), in the order the owner reads them.)
                Plugin.Log.LogInfo($"Globe drape: {mode}; shaders: Unlit/Transparent {(textured ? "found" : "NOT FOUND (no fog or land tint on the globe)")}, "
                                   + $"Hidden/Internal-Colored {(coloured ? "found" : "NOT FOUND (no darkening or edge on the globe)")}; colour space {QualitySettings.activeColorSpace}, "
                                   + $"scene fog {(RenderSettings.fog ? "ON" : "off")}{(SceneFogOff ? " (its keywords switched off for ours)" : "")}; frame {_frameMesh?.vertexCount ?? 0} vertices "
                                   + $"(theatre {_theatre.latMin}..{_theatre.latMax} / {_theatre.lonMin}..{_theatre.lonMax}; {edge}), winding {(FlipWinding ? "FLIPPED" : "as the game's terrain")}, "
                                   + $"alpha {(RestoreAlpha ? "put back" : "left")}.");
                Changed();
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"Globe drape: not made, the fog, land tint and edge are not drawn on the globe: {e}");
            }
        }

        private static CameraEvent Event => Mode == DrapeMode.AfterEverything ? CameraEvent.AfterEverything : CameraEvent.AfterForwardOpaque;

        // (The camera stops itself while paused; nothing of ours to do.)
        void IMapComponent.Pause(bool paused) { }

        // (Called by the game EVERY FRAME: deliberately empty. The owner's rule: nothing of ours per frame.)
        void IMapComponent.Poll() { }

        void IMapComponent.Release()
        {
            if (_buffer != null)
            {
                if (_camera != null)
                    _camera.RemoveCommandBuffer(Event, _buffer);
                _buffer.Release();
                _buffer = null;
            }
            // (The renderers go with the root.)
            _fogRenderer = _tintRenderer = _frameRenderer = _alphaRenderer = null;
            _weatherRenderer = _fleetRenderer = null;
            _camera = null;
            _root = null;
        }

        public void Dispose()
        {
            // (Should the instance be disposed with its world still up: the buffer off the camera first; nothing if already released.)
            ((IMapComponent)this).Release();
            foreach (UnityEngine.Object o in new UnityEngine.Object[] { _fogMesh, _tintMesh, _frameMesh, _sphereMesh, _fogMaterial, _tintMaterial, _frameMaterial, _alphaMaterial })
                if (o != null)
                    UnityEngine.Object.Destroy(o);
            // ((Package 3, second part) The front glow's mesh too.)
            if (_glowMesh != null)
                UnityEngine.Object.Destroy(_glowMesh);
            _glowMesh = null;
            // ((Package 4) The weather's and the fleets' slots.)
            foreach (UnityEngine.Object o in new UnityEngine.Object[] { _weatherMesh, _fleetMesh, _weatherMaterial, _fleetMaterial })
                if (o != null)
                    UnityEngine.Object.Destroy(o);
            _fogMesh = _tintMesh = _frameMesh = _sphereMesh = null;
            _fogMaterial = _tintMaterial = _frameMaterial = _alphaMaterial = null;
            _weatherMesh = _fleetMesh = null;
            _weatherMaterial = _fleetMaterial = null;
            if (_current == this)
                _current = null;
        }

        // Shaders, materials, the frame and the alpha sphere: once for this globe (kept over a release and rebuild of its world).
        private (bool Textured, bool Coloured) MakeOnce()
        {
            Shader textured = Shader.Find("Unlit/Transparent"), coloured = Shader.Find("Hidden/Internal-Colored");
            _linear = QualitySettings.activeColorSpace == ColorSpace.Linear;
            if (textured != null && _fogMaterial == null)
            {
                _fogMaterial = new UMaterial(textured) { name = "DCM globe fog", hideFlags = HideFlags.HideAndDontSave };
                _tintMaterial = new UMaterial(textured) { name = "DCM globe tint", hideFlags = HideFlags.HideAndDontSave };
            }
            if (textured != null && _weatherMaterial == null)
            {
                _weatherMaterial = new UMaterial(textured) { name = "DCM globe weather", hideFlags = HideFlags.HideAndDontSave };
                _fleetMaterial = new UMaterial(textured) { name = "DCM globe fleet areas", hideFlags = HideFlags.HideAndDontSave };
            }
            if (coloured != null && _frameMaterial == null)
            {
                // (Straight alpha, as the textures; the alpha pass adds 1 to the alpha and nothing to the colour.)
                _frameMaterial = Coloured(coloured, BlendMode.SrcAlpha, BlendMode.OneMinusSrcAlpha, UColor.white, "DCM globe frame");
                _alphaMaterial = Coloured(coloured, BlendMode.One, BlendMode.One, new UColor(0, 0, 0, 1), "DCM globe alpha");
            }
            if (_frameMesh == null && (_darken || _hairline))
            {
                SphereMesh frame = SphereGrid.Frame(_theatre.latMin, _theatre.latMax, _theatre.lonMin, _theatre.lonMax, ShadowDegrees, StepDeg, _hairline ? HairlineRibbonDeg : 0);
                if (!_darken)
                    OnlyHairline(frame);
                _frameMesh = ToMesh(frame, "DCM globe frame", FrameColour);
            }
            if (_sphereMesh == null)
                _sphereMesh = ToMesh(SphereGrid.Patch(-90, 90, -180, 180, -90, 90, -180, 180, AlphaStepDeg), "DCM globe alpha", _ => new Color32(255, 255, 255, 255));
            return (textured != null, coloured != null);
        }

        // (DarkenByGame with the ribbon hairline: the frame's triangles but the hairline's dropped.)
        private static void OnlyHairline(SphereMesh frame)
        {
            var kept = new System.Collections.Generic.List<int>();
            for (int k = 0; k < frame.Triangles.Count; k += 3)
                if (frame.Kinds[frame.Triangles[k]] == SphereGrid.Hairline)
                    kept.AddRange(new[] { frame.Triangles[k], frame.Triangles[k + 1], frame.Triangles[k + 2] });
            frame.Triangles.Clear();
            frame.Triangles.AddRange(kept);
        }

        private static UMaterial Coloured(Shader shader, BlendMode src, BlendMode dst, UColor colour, string name)
        {
            var m = new UMaterial(shader) { name = name, hideFlags = HideFlags.HideAndDontSave };
            m.SetInt("_SrcBlend", (int)src);
            m.SetInt("_DstBlend", (int)dst);
            m.SetInt("_Cull", (int)CullMode.Back);
            m.SetInt("_ZWrite", 0);
            m.SetInt("_ZTest", (int)CompareFunction.Always);
            m.SetColor("_Color", colour);
            return m;
        }

        // A kind's colour; the look's are sRGB bytes: made linear when the game renders in linear space (black and the alphas are the same in both).
        private Color32 FrameColour(byte kind) =>
            kind == SphereGrid.Beyond ? Lin(Beyond) : kind == SphereGrid.ShadowEdge ? ShadowDark : kind == SphereGrid.ShadowInner ? ShadowClear : Lin(Hairline);

        private Color32 Lin(Color32 c) => _linear ? (Color32)((UColor)c).linear : c;

        private static UMesh ToMesh(SphereMesh s, string name, Func<byte, Color32> colour)
        {
            int n = s.VertexCount;
            var vertices = new Vector3[n];
            var colours = new Color32[n];
            Vector2[] uv = s.Uvs.Count == 2 * n ? new Vector2[n] : null;
            for (int i = 0; i < n; i++)
            {
                vertices[i] = new Vector3(s.Positions[3 * i], s.Positions[3 * i + 1], s.Positions[3 * i + 2]);
                colours[i] = colour(s.Kinds[i]);
                if (uv != null)
                    uv[i] = new Vector2(s.Uvs[2 * i], s.Uvs[2 * i + 1]);
            }
            int[] triangles = s.Triangles.ToArray();
            if (FlipWinding)
                for (int k = 0; k < triangles.Length; k += 3)
                    (triangles[k + 1], triangles[k + 2]) = (triangles[k + 2], triangles[k + 1]);
            var mesh = new UMesh { name = name, hideFlags = HideFlags.HideAndDontSave, indexFormat = IndexFormat.UInt32 };
            mesh.vertices = vertices;
            mesh.colors32 = colours;
            if (uv != null)
                mesh.uv = uv;
            mesh.subMeshCount = 1;
            mesh.SetIndices(triangles, MeshTopology.Triangles, 0);
            mesh.bounds = new Bounds(Vector3.zero, Vector3.one * 2.2f);
            mesh.UploadMeshData(true);
            return mesh;
        }

        // A layer's patch: made when its box is first known (or changes: never in practice), clipped to the theatre, the UVs its texture's.
        private UMesh Drape(UMesh mesh, ref (double S, double N, double W, double E) meshBox, bool shown, (double S, double N, double W, double E) box,
                            Texture2D texture, string what)
        {
            if (!shown || (mesh != null && box == meshBox))
                return mesh;
            double s = Math.Max(box.S, _theatre.latMin), n = Math.Min(box.N, _theatre.latMax), w = Math.Max(box.W, _theatre.lonMin), e = Math.Min(box.E, _theatre.lonMax);
            if (!(n > s) || !(e > w))
                return mesh;
            if (mesh != null)
                UnityEngine.Object.Destroy(mesh);
            meshBox = box;
            mesh = ToMesh(SphereGrid.Patch(s, n, w, e, box.S, box.N, box.W, box.E, StepDeg), "DCM globe " + what, _ => new Color32(255, 255, 255, 255));
            Plugin.Log.LogInfo($"Globe drape: the {what} draped ({texture.width} x {texture.height} px over {box.S:0.##}..{box.N:0.##} / {box.W:0.##}..{box.E:0.##}, "
                               + $"{mesh.vertexCount} vertices).");
            return mesh;
        }

        // Something asked changed: meshes made if needed, textures set, the buffer recorded again (a one-off, never per frame).
        // ((Package 2) Never throws: a failure is logged once (Complain) and the layers that called go on.)
        private void Changed()
        {
            if (_camera == null)
                return;
            try
            {
                _fogMesh = Drape(_fogMesh, ref _fogMeshBox, _fogShown, _fogBox, _fogTexture, "fog");
                _tintMesh = Drape(_tintMesh, ref _tintMeshBox, _tintShown, _tintBox, _tintTexture, "land tint");
                if (_fogMaterial != null)
                    _fogMaterial.mainTexture = _fogShown ? _fogTexture : null;
                if (_tintMaterial != null)
                    _tintMaterial.mainTexture = _tintShown ? _tintTexture : null;
                GlowMesh();
                // ((Globe map, package 4) The weather's and the fleets' slots, as the fog's.)
                _weatherMesh = Drape(_weatherMesh, ref _weatherMeshBox, _weatherShown, _weatherBox, _weatherTexture, "weather");
                _fleetMesh = Drape(_fleetMesh, ref _fleetMeshBox, _fleetShown, _fleetBox, _fleetTexture, "fleet areas");
                if (_weatherMaterial != null)
                    _weatherMaterial.mainTexture = _weatherShown ? _weatherTexture : null;
                if (_fleetMaterial != null)
                    _fleetMaterial.mainTexture = _fleetShown ? _fleetTexture : null;
                Record();
            }
            catch (Exception e)
            {
                Complain("not recorded again after a layer changed", e);
            }
        }

        private void Record()
        {
            // ((Package 5) The terrain camera draws it: a still globe rendered again (GlobeIdle).)
            GlobeIdle.Wake(GlobeIdle.Drape);
            bool tint = _tintShown && _tintMesh != null && _tintMaterial != null;
            bool fog = _fogShown && _fogMesh != null && _fogMaterial != null;
            bool frame = _frameMesh != null && _frameMaterial != null;
            // ((Globe map, package 4)Bottom to top: the land tint, the fleets' wash, the fog, the weather (seen everywhere, never
            // under the fog of war: WeatherMapLayer), the frame.) ((Merge of packages 3 and 4) Package 3's front glow after the weather, before
            // the frame: over the fog as on the flat map (FrontGlow), and not tinted by the weather's colours. Mode C draws no glow (as package 3).)
            bool glow = _glowShown && _glowMesh != null && _frameMaterial != null;
            bool fleet = _fleetShown && _fleetMesh != null && _fleetMaterial != null;
            bool weather = _weatherShown && _weatherMesh != null && _weatherMaterial != null;
            // ((The check of the merge) The glow counts only where it is drawn: mode C draws none.)
            bool drawnGlow = glow && Mode != DrapeMode.Renderers;
            bool alpha = RestoreAlpha && _sphereMesh != null && _alphaMaterial != null && (tint || fog || frame || drawnGlow || fleet || weather);
            if (Mode == DrapeMode.Renderers)
            {
                if (_root == null)
                    return;
                _tintRenderer = Show(_tintRenderer, "DCM drape tint", _tintMesh, _tintMaterial, 3000, tint);
                _fleetRenderer = Show(_fleetRenderer, "DCM drape fleet areas", _fleetMesh, _fleetMaterial, 3001, fleet);
                _fogRenderer = Show(_fogRenderer, "DCM drape fog", _fogMesh, _fogMaterial, 3002, fog);
                _weatherRenderer = Show(_weatherRenderer, "DCM drape weather", _weatherMesh, _weatherMaterial, 3003, weather);
                _frameRenderer = Show(_frameRenderer, "DCM drape frame", _frameMesh, _frameMaterial, 3004, frame);
                _alphaRenderer = Show(_alphaRenderer, "DCM drape alpha", _sphereMesh, _alphaMaterial, 3005, alpha);
                return;
            }
            if (_buffer == null)
                return;
            _buffer.Clear();
            Matrix4x4 at = AtRoot && _root != null ? _root.transform.localToWorldMatrix : Matrix4x4.identity;
            // (ClearDepth: see the constant. The depth only; the terrain's colour stays.)
            if (ClearDepth && (tint || fog || frame || fleet || weather))
                _buffer.ClearRenderTarget(true, false, UColor.clear);
            if (SceneFogOff && (tint || fog || fleet || weather))
            {
                _buffer.DisableShaderKeyword("FOG_LINEAR");
                _buffer.DisableShaderKeyword("FOG_EXP");
                _buffer.DisableShaderKeyword("FOG_EXP2");
            }
            if (tint)
                _buffer.DrawMesh(_tintMesh, at, _tintMaterial, 0, 0);
            if (fleet)
                _buffer.DrawMesh(_fleetMesh, at, _fleetMaterial, 0, 0);
            if (fog)
                _buffer.DrawMesh(_fogMesh, at, _fogMaterial, 0, 0);
            if (weather)
                _buffer.DrawMesh(_weatherMesh, at, _weatherMaterial, 0, 0);
            // ((Package 3, second part) The front line's glow over the fog (and the weather: the merge), under the frame (FrontGlow).)
            if (glow)
                _buffer.DrawMesh(_glowMesh, at, _frameMaterial, 0, 0);
            if (frame)
                _buffer.DrawMesh(_frameMesh, at, _frameMaterial, 0, 0);
            if (alpha)
                _buffer.DrawMesh(_sphereMesh, at, _alphaMaterial, 0, 0);
        }

        // (Mode C) One renderer on the map layer under the root, made the first time it is shown.
        private MeshRenderer Show(MeshRenderer renderer, string name, UMesh mesh, UMaterial material, int queue, bool on)
        {
            if (!on || mesh == null)
            {
                if (renderer != null)
                    renderer.enabled = false;
                return renderer;
            }
            if (renderer == null)
            {
                var go = new GameObject(name) { layer = MapCamera.MapLayer };
                go.transform.SetParent(_root.transform, false);
                go.AddComponent<MeshFilter>();
                renderer = go.AddComponent<MeshRenderer>();
                renderer.shadowCastingMode = ShadowCastingMode.Off;
                renderer.receiveShadows = false;
            }
            renderer.GetComponent<MeshFilter>().sharedMesh = mesh;
            material.renderQueue = queue;
            renderer.sharedMaterial = material;
            renderer.enabled = true;
            return renderer;
        }
    }
}
