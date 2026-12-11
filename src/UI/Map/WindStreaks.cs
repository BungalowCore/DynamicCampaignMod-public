using System;
using System.Collections.Generic;
using System.Diagnostics;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Game.Mirror;
using Noesis;
using UnityEngine.Rendering;
using BlendMode = UnityEngine.Rendering.BlendMode;
using GL = UnityEngine.GL;
using GeoBounds = DynamicCampaignMod.Core.Data.GeoBounds;
using MapBase = MapControl.MapBase;
using RenderTexture = UnityEngine.RenderTexture;
using UColor = UnityEngine.Color;
using UMesh = UnityEngine.Mesh;
using UMaterial = UnityEngine.Material;

namespace DynamicCampaignMod.UI.Map
{
    // (F3: the wind effect halved the frame rate; now fast with no fewer particles, more if anything, like Windy;
    // each particle one curved streak, not an arrow) The wind particles drawn Windy's way. Before, a few hundred arrows were four Noesis Paths
    // whose StreamGeometry (each trail's 8 segments as figures, 9 map projections a particle) was rebuilt and so tessellated by Noesis every
    // frame. Now: the particles' engine in Core (WindParticles: flat arrays, the wind from a flat copy of the hour's grid), each particle's
    // step of the frame one short strip of ONE Unity mesh drawn into a render texture, the texture's last frames faded each frame (multiplied
    // by exp(-dt / FadeSeconds)): the trails are the texture's, a streak's tail fades by itself. The texture is one Noesis Image over the map,
    // nothing in Noesis' tree changes but its opacity's last digit (so the view repaints). Nothing allocated a frame.
    // ((Globe map, package 4) The view is the exact orthographic one (ViewAffine.OnSphere: the projection's centre and the map's
    // MapToViewMatrix, read once a frame); the far side's streaks die, births only on the disc. A pan turns the globe, so the trails cannot be
    // shifted as one picture: they are cleared when the centre or the zoom moves and grow back within FadeSeconds (the recommended default:
    // the streaks lose their tails while the globe turns and grow them back).)
    internal sealed class WindStreaks
    {
        public const double FadeSeconds = 0.3, HalfWidthPx = 1.1, PixelsPerKnotSecond = 1.5;
        // ((Globe map, package 4) Read by WeatherMapLayer: the wind on the globe by the exact orthographic view; false, the fallback: hidden on
        // the globe, as before package 4.)
        public const bool OrthoOnGlobe = true;
        private const MeshUpdateFlags Quiet = MeshUpdateFlags.DontValidateIndices | MeshUpdateFlags.DontRecalculateBounds
                                              | MeshUpdateFlags.DontNotifyMeshUsers | MeshUpdateFlags.DontResetBoneBounds;

        private readonly WindParticles _particles = new WindParticles();
        private RenderTexture _texture;
        private readonly List<(RenderTexture Texture, int Frames)> _retired = new List<(RenderTexture, int)>();
        private UMaterial _lines, _fade, _clear;
        private UMesh _mesh;
        private WindField _field;
        private WeatherGrid _fieldOf;
        private ViewAffine _last;
        private bool _hasLast, _failed, _flipped, _probed, _visible;
        private float _viewWidth, _viewHeight;
        private int _opacityFlip, _releaseIn = -1;

        public Image Image { get; } = new Image
        {
            Stretch = Stretch.Fill, IsHitTestVisible = false, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            Visibility = Visibility.Collapsed,
        };

        public int Count => _visible ? _particles.Count : 0;

        // What it costs the main thread (ms): the engine's step, the whole frame (step, mesh upload, the draws), averaged over a window.
        private double _stepMs, _totalMs;
        private int _timed, _windows;

        // Hidden: nothing drawn, the particles forgotten (born again in the view when shown). The textures' memory let
        // go a few frames later (Noesis may still draw the frame it has; called every frame while hidden: WeatherMapLayer.Frame), made
        // again when shown (Ready).
        public void Hide()
        {
            if (_visible)
            {
                _visible = false;
                Image.Visibility = Visibility.Collapsed;
                Image.Source = null;
                _particles.Reset();
                _hasLast = false;
            }
            if (_releaseIn < 0 && (_texture != null && _texture.IsCreated() || _retired.Count > 0))
                _releaseIn = 4;
            if (_releaseIn < 0 || _releaseIn-- > 0)
                return;
            _texture?.Release();
            foreach (var (texture, _) in _retired)
                Destroy(texture);
            _retired.Clear();
        }

        public void Frame(MapBase map, WeatherFrame frame, GeoBounds bounds, double dt)
        {
            // ((Globe map, package 5) Only on the globe's orthographic view: none on the black map of a globe that could not be made.)
            if (_failed || frame?.Grid == null || !(map.MapProjection is MapControl.OrthographicProjection))
            {
                Hide();
                return;
            }
            long start = Stopwatch.GetTimestamp();
            float w = map.RenderSize.Width, h = map.RenderSize.Height;
            if (w < 2 || h < 2)
                return;
            RenderTexture before = RenderTexture.active;
            bool pushed = false;
            try
            {
                if (!Ready(w, h))
                    return;
                if (!ReferenceEquals(frame.Grid, _fieldOf))
                {
                    _fieldOf = frame.Grid;
                    // (The last hour's arrays filled again: the same grid's size every hour.)
                    _field = WindField.Of(frame.Grid, _field);
                }
                // ((Globe map, package 4) The globe's exact view.)
                ViewAffine view = OnSphere(map);
                if (w != _viewWidth || h != _viewHeight)
                {
                    _viewWidth = w;
                    _viewHeight = h;
                    Image.Width = w;
                    Image.Height = h;
                    _hasLast = false;
                }
                // ((Globe map, package 4) The trails kept only while nothing moved (the same matrix, the same centre): a pan turns the globe,
                // no shift of the picture follows it.)
                bool same = _hasLast && _last.Sphere && SameSphere(view, _last);
                RenderTexture.active = _texture;
                GL.PushMatrix();
                pushed = true;
                PixelMatrix(w, h);
                // The trails of the frames before: kept or cleared; then faded.
                if (!same || ClearDue(dt))
                    ClearAll();
                _last = view;
                _hasLast = true;
                Quad(_fade, new UColor(0, 0, 0, (float)Math.Exp(-dt / FadeSeconds)), 0, 0, w, h);
                // This frame's steps, one strip each, one mesh.
                long stepStart = Stopwatch.GetTimestamp();
                double pxPerUnit = _texture.width / (double)w;
                _particles.Step(_field, view, w, h, dt, PixelsPerKnotSecond, HalfWidthPx / pxPerUnit, bounds.latMin, bounds.latMax);
                _stepMs += Ms(stepStart);
                if (_sphereFrames < 300 && ++_sphereFrames == 300)
                    Plugin.Log.LogInfo($"Wind particles: on the globe, exact orthographic view, trails cleared on a pan; {_particles.SpawnsOffDisc} of {_particles.Spawns} spawns "
                                       + "off the disc rejected (first 300 frames).");
                int n = _particles.Count;
                _mesh.SetVertexBufferData(_particles.Positions, 0, 0, n * WindParticles.VerticesPer * 3, 0, Quiet);
                _mesh.SetVertexBufferData(_particles.Colours, 0, 0, n * WindParticles.VerticesPer, 1, Quiet);
                _mesh.SetSubMesh(0, new SubMeshDescriptor(0, n * WindParticles.IndicesPer)
                {
                    firstVertex = 0, vertexCount = n * WindParticles.VerticesPer, bounds = new UnityEngine.Bounds(UnityEngine.Vector3.zero, UnityEngine.Vector3.one * 1e7f),
                }, Quiet);
                if (n > 0)
                {
                    _lines.SetPass(0);
                    UnityEngine.Graphics.DrawMeshNow(_mesh, UnityEngine.Matrix4x4.identity);
                }
                if (!_visible)
                {
                    _visible = true;
                    Image.Visibility = Visibility.Visible;
                }
                // (Noesis repaints what changed: the image's opacity a hair off every other frame, nothing else in its tree touched.)
                Image.Opacity = (_opacityFlip ^= 1) == 0 ? 1f : 0.998f;
                Retire();
            }
            catch (Exception e)
            {
                _failed = true;
                Hide();
                Plugin.Log.LogError($"Wind particles: switched off after an error: {e}");
                return;
            }
            finally
            {
                if (pushed)
                    GL.PopMatrix();
                RenderTexture.active = before;
            }
            _totalMs += Ms(start);
            if (++_timed == 300)
            {
                string text = $"Wind particles: {_particles.Count} streaks, {_totalMs / _timed:0.000} ms a frame on the main thread (engine {_stepMs / _timed:0.000} ms,"
                              + $" the rest the mesh upload and the draws), texture {_texture.width} x {_texture.height} {_texture.format}.";
                if (_windows++ == 0)
                    Plugin.Log.LogInfo(text);
                else
                    Plugin.Log.LogDebug(text);
                _timed = 0;
                _stepMs = _totalMs = 0;
            }
        }

        private static double Ms(long since) => (Stopwatch.GetTimestamp() - since) * 1000.0 / Stopwatch.Frequency;

        // ((Globe map, package 4) The globe's frames drawn, for the one log line after the first 300.)
        private int _sphereFrames;

        // ((Globe map, package 4) The globe's view, exact: the projection's centre and the map's matrix, once a frame.)
        private static ViewAffine OnSphere(MapBase map)
        {
            Matrix m = map.ViewTransform.MapToViewMatrix;
            MapControl.Location centre = map.MapProjection.Center;
            return ViewAffine.OnSphere(centre.Latitude, centre.Longitude, m.M11, m.M12, m.M21, m.M22, m.OffsetX, m.OffsetY);
        }

        // (Nothing moved: the same matrix and centre.)
        private static bool SameSphere(in ViewAffine a, in ViewAffine b) => a.Same(b);

        private static void ClearAll() => GL.Clear(false, true, UColor.clear);

        // An 8-bit texture (no float format on this card) keeps faint trails for ever: a fade rounds a low value back
        // to itself. Cleared every ClearSeconds then; never with a float texture.
        private const double ClearSeconds = 3;
        private double _sinceClear;

        private bool ClearDue(double dt)
        {
            if (_texture.format != UnityEngine.RenderTextureFormat.ARGB32)
                return false;
            _sinceClear += dt;
            if (_sinceClear < ClearSeconds)
                return false;
            _sinceClear = 0;
            return true;
        }

        // The view's units onto the texture, y down (or up, as the probe found).
        private void PixelMatrix(float w, float h)
        {
            if (_flipped)
                GL.LoadPixelMatrix(0, w, 0, h);
            else
                GL.LoadPixelMatrix(0, w, h, 0);
        }

        private static void Quad(UMaterial material, UColor colour, float x0, float y0, float x1, float y1)
        {
            material.SetPass(0);
            GL.Begin(GL.QUADS);
            GL.Color(colour);
            GL.Vertex3(x0, y0, 0);
            GL.Vertex3(x1, y0, 0);
            GL.Vertex3(x1, y1, 0);
            GL.Vertex3(x0, y1, 0);
            GL.End();
        }

        // ---------------------------------------------------------------------------------------------------------------------------
        // The texture (the view's size in the screen's pixels), the mesh and the materials: made at the first frame shown, again when the
        // view's size in pixels changes or the device lost the texture.

        private bool Ready(float w, float h)
        {
            if (_lines == null)
            {
                UnityEngine.Shader shader = UnityEngine.Shader.Find("Hidden/Internal-Colored");
                if (shader == null)
                {
                    _failed = true;
                    Plugin.Log.LogError("Wind particles: the game has no Hidden/Internal-Colored shader; the particles are off.");
                    return false;
                }
                _lines = Material(shader, BlendMode.One, BlendMode.OneMinusSrcAlpha);
                _fade = Material(shader, BlendMode.Zero, BlendMode.SrcAlpha);
                _clear = Material(shader, BlendMode.One, BlendMode.Zero);
                _mesh = new UMesh { hideFlags = UnityEngine.HideFlags.HideAndDontSave, name = "DCM wind streaks" };
                _mesh.MarkDynamic();
                _mesh.SetVertexBufferParams(WindParticles.MaxCount * WindParticles.VerticesPer,
                    new VertexAttributeDescriptor(VertexAttribute.Position, VertexAttributeFormat.Float32, 3, 0),
                    new VertexAttributeDescriptor(VertexAttribute.Color, VertexAttributeFormat.UNorm8, 4, 1));
                int indices = WindParticles.MaxCount * WindParticles.IndicesPer;
                _mesh.SetIndexBufferParams(indices, IndexFormat.UInt32);
                _mesh.SetIndexBufferData(WindParticles.Indices(), 0, 0, indices, Quiet);
                _mesh.subMeshCount = 1;
                _mesh.bounds = new UnityEngine.Bounds(UnityEngine.Vector3.zero, UnityEngine.Vector3.one * 1e7f);
                Probe();
                if (_failed)
                    return false;
            }
            _releaseIn = -1;
            // (The view's size in the screen's pixels; no finer than the view's own units above 1440p: memory.)
            double scale = Math.Max(0.5, Math.Min(UnityEngine.Screen.height > 1440 ? 1 : 2, UnityEngine.Screen.width / (double)w));
            int pw = Math.Max(16, (int)Math.Round(w * scale)), ph = Math.Max(16, (int)Math.Round(h * scale));
            if (_texture != null && _texture.width == pw && _texture.height == ph)
            {
                if (_texture.IsCreated() && Image.Source != null)
                    return true;
                // (Let go while hidden, or lost by the device: made again in place, the image given it anew: its native texture is new.)
                _texture.Create();
            }
            else
            {
                if (_texture != null)
                    _retired.Add((_texture, 4));
                // (A float format: a fade never sticks on a faint value; 8 bits only on a card with neither, cleared every ClearSeconds.)
                UnityEngine.RenderTextureFormat format = UnityEngine.SystemInfo.SupportsRenderTextureFormat(UnityEngine.RenderTextureFormat.ARGBHalf)
                    ? UnityEngine.RenderTextureFormat.ARGBHalf
                    : UnityEngine.SystemInfo.SupportsRenderTextureFormat(UnityEngine.RenderTextureFormat.ARGBFloat)
                        ? UnityEngine.RenderTextureFormat.ARGBFloat : UnityEngine.RenderTextureFormat.ARGB32;
                _texture = Texture(pw, ph, format, "DCM wind streaks", UnityEngine.FilterMode.Bilinear);
                Plugin.Log.LogInfo($"Wind particles: a {pw} x {ph} {format} texture over the {w:0} x {h:0} view, up to {WindParticles.MaxCount} streaks"
                                   + $" (one per {WindParticles.AreaPerParticle:0} units²){(_flipped ? ", drawn the other way up (the probe)" : "")}.");
            }
            RenderTexture before = RenderTexture.active;
            RenderTexture.active = _texture;
            GL.Clear(false, true, UColor.clear);
            RenderTexture.active = before;
            Image.Source = new TextureSource(_texture);
            _hasLast = false;
            return true;
        }

        private static RenderTexture Texture(int w, int h, UnityEngine.RenderTextureFormat format, string name, UnityEngine.FilterMode filter)
        {
            var texture = new RenderTexture(w, h, 0, format, UnityEngine.RenderTextureReadWrite.Linear)
            {
                name = name, hideFlags = UnityEngine.HideFlags.HideAndDontSave, filterMode = filter,
                wrapMode = UnityEngine.TextureWrapMode.Clamp, useMipMap = false, autoGenerateMips = false,
            };
            texture.Create();
            return texture;
        }

        private static UMaterial Material(UnityEngine.Shader shader, BlendMode source, BlendMode destination)
        {
            var material = new UMaterial(shader) { hideFlags = UnityEngine.HideFlags.HideAndDontSave };
            material.SetInt("_SrcBlend", (int)source);
            material.SetInt("_DstBlend", (int)destination);
            material.SetInt("_Cull", (int)CullMode.Off);
            material.SetInt("_ZWrite", 0);
            material.SetInt("_ZTest", (int)CompareFunction.Always);
            return material;
        }

        // Once: which way up the pixel matrix draws into a render texture here (the view's top half drawn white into a small texture, read
        // back). The game's textures are shown row 0 at the bottom (FogLayer, the weather image): the view's top must land in the top rows.
        private void Probe()
        {
            if (_probed)
                return;
            _probed = true;
            RenderTexture probe = null;
            UnityEngine.Texture2D read = null;
            RenderTexture before = RenderTexture.active;
            try
            {
                probe = new RenderTexture(8, 8, 0, UnityEngine.RenderTextureFormat.ARGB32, UnityEngine.RenderTextureReadWrite.Linear) { hideFlags = UnityEngine.HideFlags.HideAndDontSave };
                probe.Create();
                RenderTexture.active = probe;
                GL.Clear(false, true, UColor.clear);
                GL.PushMatrix();
                GL.LoadPixelMatrix(0, 8, 8, 0);
                Quad(_clear, UColor.white, 0, 0, 8, 4);
                GL.PopMatrix();
                read = new UnityEngine.Texture2D(8, 8, UnityEngine.TextureFormat.RGBA32, false);
                read.ReadPixels(new UnityEngine.Rect(0, 0, 8, 8), 0, 0, false);
                read.Apply(false);
                float top = read.GetPixel(4, 6).a, bottom = read.GetPixel(4, 1).a;
                // (Neither half lit, or both: the drawing doesn't work here as it should; the particles off rather
                // than drawn wrong.)
                if ((top > 0.5f) == (bottom > 0.5f))
                {
                    _failed = true;
                    Plugin.Log.LogError($"Wind particles: the probe read the top {top:0.0}, the bottom {bottom:0.0} (one half lit expected); the particles are off.");
                    return;
                }
                _flipped = bottom > 0.5f;
                Plugin.Log.LogInfo($"Wind particles: the probe read the top {top:0.0}, the bottom {bottom:0.0}: {(_flipped ? "drawn the other way up" : "drawn as the view")}.");
            }
            catch (Exception e)
            {
                _failed = true;
                Plugin.Log.LogError($"Wind particles: the probe failed ({e.Message}); the particles are off.");
            }
            finally
            {
                RenderTexture.active = before;
                if (probe != null)
                {
                    probe.Release();
                    UnityEngine.Object.Destroy(probe);
                }
                if (read != null)
                    UnityEngine.Object.Destroy(read);
            }
        }

        // Textures replaced a few frames ago (Noesis may still have drawn the old one): let go.
        private void Retire()
        {
            for (int i = _retired.Count - 1; i >= 0; i--)
            {
                var (texture, frames) = _retired[i];
                if (frames > 0)
                {
                    _retired[i] = (texture, frames - 1);
                    continue;
                }
                Destroy(texture);
                _retired.RemoveAt(i);
            }
        }

        private static void Destroy(RenderTexture texture)
        {
            if (texture == null)
                return;
            texture.Release();
            UnityEngine.Object.Destroy(texture);
        }

        public void Dispose()
        {
            Image.Source = null;
            Destroy(_texture);
            foreach (var (texture, _) in _retired)
                Destroy(texture);
            _retired.Clear();
            _texture = null;
            foreach (UnityEngine.Object o in new UnityEngine.Object[] { _lines, _fade, _clear, _mesh })
                if (o != null)
                    UnityEngine.Object.Destroy(o);
            _lines = _fade = _clear = null;
            _mesh = null;
            _fieldOf = null;
            _field = null;
            _hasLast = _visible = false;
            _releaseIn = -1;
            _particles.Reset();
        }
    }
}
