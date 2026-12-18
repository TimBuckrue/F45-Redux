// F45-Redux 3.1: real-time sun shadows and ambient occlusion in the two levels, drawn with the mod's own shader
// bundle (f45redux_shaders.bundle, built from shaders_project; notes\DESIGN.md 3.1; the file was friendly45_shaders.bundle
// before 4.2, and only the file was renamed: its shaders keep their names, Hidden/Friendly45/*).
//
// Why this way: the game's shaders neither cast nor receive shadows (no ShadowCaster pass, no _MAIN_LIGHT_SHADOWS
// variants) and its URP has main-light shadows off, so the mod does both halves itself:
//   - casting: once per frame (and again for a camera far from the last one), the sun's cascaded shadow map is drawn
//     from the opaque renderers the sun can see in each cascade (culled with the cascade's light-space box), with the
//     bundle's caster shader as DrawingSettings.overrideShader, so every renderer keeps its own material properties
//     (alpha-tested leaves clip with their own texture). H3VR's quality levels: map size, cascades, distance, splits.
//   - receiving: a full-screen pass after the opaques and the sky (RenderPassEvent.AfterRenderingSkybox, before the
//     transparents) multiplies the lit image by (A * ao + S * vis) / (A + S): ambient A from the level's spherical
//     harmonics, sun S, visibility vis from the map, ambient occlusion ao (Resolve shader header and DESIGN.md).
// The game's URP runs the RenderGraph path (URP global settings: RenderGraph compatibility mode off), so the pass is a
// ScriptableRenderPass with RecordRenderGraph, enqueued per camera from RenderPipelineManager.beginCameraRendering; it
// asks URP for the camera depth texture (ConfigureInput(Depth): URP copies depth after the sky, before this pass).
// Nothing of the game's own state is changed: no renderer feature, URP asset field, or camera setting. Leaving the
// level unhooks the callback and releases the shadow map; the materials are destroyed.
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;
using UnityEngine.XR;

namespace F45Redux
{
    internal static class F45Shading
    {
        internal const string BundleFile = "f45redux_shaders.bundle";
        internal const string GameUnity = "6000.3.3f1";
        internal const string CasterName = "Hidden/Friendly45/ShadowCaster", ResolveName = "Hidden/Friendly45/Resolve", AoName = "Hidden/Friendly45/AmbientOcclusion",
            GradeName = "Hidden/Friendly45/Grade", NormalsName = "Hidden/Friendly45/Normals";

        // ---------------------------------------------------------------------------------------------- the bundle
        static bool loadTried;
        static AssetBundle bundle;
        internal static Shader CasterShader, ResolveShader, AoShader, GradeShader, NormalsShader;
        /// <summary>3.7: the rendering layer bit the level puts on its foliage renderers (the trees' needle and leaf cards,
        /// plants); the normals pass draws those</summary>
        internal const uint FoliageLayerBit = 1u << 20;
        /// <summary>3.8.11: the level's loose props (pots, cans, clay pigeons, plates). Their meshes are a few flat faces
        /// with smooth normals; a normal read from the depth buffer is each face's own, so the resolve shaded them face
        /// by face. Their mesh normals are drawn for the resolve as the foliage's are.</summary>
        internal const uint PropLayerBit = 1u << 21;

        internal static int TagProps(GameObject root)
        {
            int n = 0;
            if (root == null) return 0;
            foreach (var r in root.GetComponentsInChildren<MeshRenderer>(true))
            {
                if (r == null || (r.renderingLayerMask & (FoliageLayerBit | PropLayerBit)) != 0) continue;
                r.renderingLayerMask |= PropLayerBit;
                n++;
            }
            return n;
        }
        internal static bool FoliageNormalsAvailable => NormalsShader != null && NormalsShader.isSupported;
        internal static string BundleState = "not loaded yet";
        internal static bool ShadowsSupported, AoSupported;

        /// <summary>loads the bundle once per session (a few shaders; kept loaded so the settings page knows whether
        /// the rows apply) and checks that this GPU and graphics API can run every shader in it</summary>
        internal static bool Load()
        {
            if (loadTried) return bundle != null;
            loadTried = true;
            string path = System.IO.Path.Combine(Plugin.PluginDir ?? ".", BundleFile);
            try
            {
                if (!System.IO.File.Exists(path)) { BundleState = $"absent ({path}): Shadow Quality and Ambient Occlusion are dimmed"; return false; }
                bundle = AssetBundle.LoadFromFile(path);
                if (bundle == null)
                {
                    BundleState = $"present but did not load ({path}; built for Unity {GameUnity}, this is {Application.unityVersion}): Shadow Quality and Ambient Occlusion are dimmed";
                    return false;
                }
                foreach (var s in bundle.LoadAllAssets<Shader>())
                {
                    if (s == null) continue;
                    if (s.name == CasterName) CasterShader = s;
                    else if (s.name == ResolveName) ResolveShader = s;
                    else if (s.name == AoName) AoShader = s;
                    else if (s.name == GradeName) GradeShader = s;
                    else if (s.name == NormalsName) NormalsShader = s;
                }
                var missing = new List<string>();
                var unsupported = new List<string>();
                foreach (var (n, s) in new[] { (CasterName, CasterShader), (ResolveName, ResolveShader), (AoName, AoShader), (GradeName, GradeShader) })
                {
                    if (s == null) missing.Add(n);
                    else if (!s.isSupported) unsupported.Add(n);
                }
                bool shadowMaps = SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.Shadowmap);
                bool api = SystemInfo.graphicsDeviceType == GraphicsDeviceType.Vulkan || SystemInfo.graphicsDeviceType == GraphicsDeviceType.Direct3D11;
                ShadowsSupported = api && shadowMaps && CasterShader != null && CasterShader.isSupported && ResolveShader != null && ResolveShader.isSupported;
                AoSupported = api && ResolveShader != null && ResolveShader.isSupported && AoShader != null && AoShader.isSupported;
                BundleState = $"loaded ({path}); Unity {Application.unityVersion} (bundle built for {GameUnity}), {SystemInfo.graphicsDeviceType}" +
                              (missing.Count > 0 ? $"; MISSING shaders {string.Join(", ", missing.ToArray())}" : "") +
                              (unsupported.Count > 0 ? $"; NOT SUPPORTED on this GPU/API: {string.Join(", ", unsupported.ToArray())}" : "") +
                              (!shadowMaps ? "; no shadow-map render texture format" : "") +
                              (!api ? $"; the bundle holds Vulkan and Direct3D 11 programs only" : "") +
                              $"; shadows {(ShadowsSupported ? "available" : "unavailable (row dimmed)")}, ambient occlusion {(AoSupported ? "available" : "unavailable (row dimmed)")}" +
                              $", H3VR grading pass {(api && GradeShader != null && GradeShader.isSupported ? "available" : "unavailable (Post Processing H3VR uses fitted URP values)")}";
                return true;
            }
            catch (Exception e)
            {
                BundleState = $"failed to load ({path}): {e.Message}: Shadow Quality and Ambient Occlusion are dimmed";
                bundle = null;
                return false;
            }
            finally { Plugin.Log.LogInfo("[F45] shader bundle: " + BundleState); }
        }

        internal static bool ShadowsAvailable => Load() && ShadowsSupported;
        internal static bool AoAvailable => Load() && AoSupported;
        internal static bool GradeAvailable => Load() && GradeShader != null && GradeShader.isSupported &&
                                               (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Vulkan || SystemInfo.graphicsDeviceType == GraphicsDeviceType.Direct3D11);

        // ---------------------------------------------------------------------------------------------- per level state
        static LevelBuilder level;
        static bool hooked;
        internal static bool Hooked => hooked;
        internal static bool ShadowsOn, AoOn;
        internal static int Cascades, MapSize, TileSize, AtlasW, AtlasH;
        internal static float Distance;
        internal static string Status = "off";
#if !RELEASE
        // 4.3.1: the developer build's one-time screenshot (AutotestShot.cs) draws with its own shadow level and splits,
        // and puts them back after
        internal static F45Graphics.ShadowLevel? ShotLevel;
        internal static Vector3? ShotSplit;
#endif
        static F45Pass pass;
        static Material resolveMat, aoMat, normalsMat;
        static RenderTexture shadowRT;
        static RTHandle shadowHandle;
        internal static int LiveTextures => shadowRT != null ? 1 : 0;
        internal static int LiveMaterials => (resolveMat != null ? 1 : 0) + (aoMat != null ? 1 : 0) + (normalsMat != null ? 1 : 0);
        static Light sun;
        static readonly Vector4[] shPoly = new Vector4[9];
        static float fogDensity;

        // counters for the self-test and the log
        internal static int ShadowMapRenders, ResolveDraws, AoDraws, CamerasSkipped;
        static bool aoNightNoted;
        internal static string LastError, LastCameraInfo = "", StereoNote = "";
        static readonly HashSet<int> loggedCameras = new HashSet<int>();

        /// <summary>F45Graphics.Apply: starts, changes, or stops the passes for the level's current settings</summary>
        internal static string Apply(LevelBuilder b)
        {
            level = b;
            var sh = F45Graphics.ShadowLevels[F45Graphics.ShadowIndex];
#if !RELEASE
            if (ShotLevel.HasValue) sh = ShotLevel.Value;       // 4.3.1: the one-time screenshot (AutotestShot.cs)
#endif
            bool night = b != null && b.Variant == "night";
            sun = RenderSettings.sun;
            bool wantShadows = b != null && sh.On && ShadowsAvailable && sun != null && sun.type == LightType.Directional && (!night || F45Graphics.NightShadows);
            // 3.8.6: no AO by night. H3VR's night is lit only by the Vendo's lamp (range 5.5 m) over an ambient of about
            // 0.004, so the occlusion has almost nothing to darken: at the lamp's pool, with it on, the mean change was
            // 0.00/255 and no pixel changed by more than 4/255, while its passes (and the depth copy and resolve they bring
            // in) cost 0.55 ms. The option stays, for the day level
            bool wantAo = b != null && F45Graphics.Ao && AoAvailable && !night;
            if (b != null && F45Graphics.Ao && AoAvailable && night && !aoNightNoted)
            {
                aoNightNoted = true;
                Plugin.Log.LogInfo("[F45] ambient occlusion is not drawn by night: the night has no light for it to darken (the setting applies to the day level)");
            }
            if (!wantShadows && !wantAo)
            {
                Stop("nothing to draw");
                Status = sh.On && !ShadowsAvailable || F45Graphics.Ao && !AoAvailable && !night ? "off: " + BundleState
                       : night && sh.On && !F45Graphics.NightShadows ? "off (night: H3VR's night has no sun shadows; Lighting.NightMoonShadows)" : "off";
                return Status;
            }
            try
            {
                ShadowsOn = wantShadows; AoOn = wantAo;
                Cascades = sh.Cascades; Distance = sh.Distance; MapSize = sh.MapSize;
                TileSize = Cascades == 1 ? MapSize : MapSize / 2;
                AtlasW = Cascades == 1 ? MapSize : MapSize;
                AtlasH = Cascades == 4 ? MapSize : Cascades == 2 ? MapSize / 2 : MapSize;
                if (ShadowsOn) EnsureShadowMap(AtlasW, AtlasH); else ReleaseShadowMap();
                if (resolveMat == null) resolveMat = new Material(ResolveShader) { name = "F45 resolve", hideFlags = HideFlags.DontSave };
                if (ShadowsOn && FoliageNormalsAvailable && normalsMat == null) normalsMat = new Material(NormalsShader) { name = "F45 foliage normals", hideFlags = HideFlags.DontSave };
                if (AoOn && aoMat == null) aoMat = new Material(AoShader) { name = "F45 ambient occlusion", hideFlags = HideFlags.DontSave };
                SetKeyword(resolveMat, "F45_CASCADES2", ShadowsOn && Cascades == 2);
                SetKeyword(resolveMat, "F45_CASCADES4", ShadowsOn && Cascades == 4);
                SetKeyword(resolveMat, "F45_NOSHADOWS", !ShadowsOn);
                SetKeyword(resolveMat, "F45_AO", AoOn);
                FitAmbient(RenderSettings.ambientProbe, shPoly);
                fogDensity = RenderSettings.fog && RenderSettings.fogMode == FogMode.ExponentialSquared ? RenderSettings.fogDensity : 0f;
                if (pass == null) pass = new F45Pass();
                F45ShadowFit.Invalidate();
                if (!hooked) { RenderPipelineManager.beginCameraRendering += OnBeginCamera; hooked = true; }
                Status = (ShadowsOn ? $"sun shadows: {Cascades} cascade(s), {Distance} m, {AtlasW}x{AtlasH} map ({TileSize} per cascade)" : "no sun shadows") +
                         (AoOn ? "; ambient occlusion on" : "") + (night && ShadowsOn ? " (night: the moon casts, Lighting.NightMoonShadows)" : "");
            }
            catch (Exception e)
            {
                Plugin.Log.LogError("[F45] shading could not start (the level stays as without it): " + e);
                Stop("failed: " + e.Message);
                Status = "failed: " + e.Message;
            }
            return Status;
        }

        static void SetKeyword(Material m, string k, bool on) { if (on) m.EnableKeyword(k); else m.DisableKeyword(k); }

        internal static void Stop(string why)
        {
            if (hooked) { RenderPipelineManager.beginCameraRendering -= OnBeginCamera; hooked = false; }
            ShadowsOn = AoOn = false;
            ReleaseShadowMap();
            if (resolveMat != null) { UnityEngine.Object.Destroy(resolveMat); resolveMat = null; }
            if (aoMat != null) { UnityEngine.Object.Destroy(aoMat); aoMat = null; }
            if (normalsMat != null) { UnityEngine.Object.Destroy(normalsMat); normalsMat = null; }
            loggedCameras.Clear();
            Status = "off (" + why + ")";
        }

        /// <summary>leaving the level: everything the passes held is released (the bundle stays loaded)</summary>
        internal static void LevelGone(LevelBuilder b)
        {
            if (level != b && level != null) return;
            Stop("left the level");
            level = null;
        }

        static void EnsureShadowMap(int w, int h)
        {
            if (shadowRT != null && shadowRT.width == w && shadowRT.height == h) return;
            ReleaseShadowMap();
            shadowRT = new RenderTexture(w, h, 32, RenderTextureFormat.Shadowmap)
            {
                name = "F45 sun shadow map", filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp, useMipMap = false, autoGenerateMips = false,
                hideFlags = HideFlags.DontSave,
            };
            shadowRT.Create();
            shadowHandle = RTHandles.Alloc(shadowRT);
        }

        static void ReleaseShadowMap()
        {
            if (shadowHandle != null) { RTHandles.Release(shadowHandle); shadowHandle = null; }
            if (shadowRT != null) { shadowRT.Release(); UnityEngine.Object.Destroy(shadowRT); shadowRT = null; }
        }

        // the level's ambient as the 9 polynomial terms the resolve shader evaluates; fitted by least squares to Unity's
        // own evaluation of the probe (SphericalHarmonicsL2.Evaluate, what the game's shaders get), so no SH convention
        // has to be assumed. Exact: an L2 probe is a quadratic polynomial of the direction.
        internal static void FitAmbient(SphericalHarmonicsL2 sh, Vector4[] outPoly)
        {
            const int N = 64;
            var dirs = new Vector3[N];
            var res = new Color[N];
            float golden = Mathf.PI * (3f - Mathf.Sqrt(5f));
            for (int i = 0; i < N; i++)
            {
                float y = 1f - 2f * (i + 0.5f) / N, r = Mathf.Sqrt(Mathf.Max(0f, 1f - y * y)), t = golden * i;
                dirs[i] = new Vector3(Mathf.Cos(t) * r, y, Mathf.Sin(t) * r);
            }
            sh.Evaluate(dirs, res);
            var ata = new double[9, 9];
            var atb = new double[3, 9];
            var row = new double[9];
            for (int i = 0; i < N; i++)
            {
                Basis(dirs[i], row);
                for (int a = 0; a < 9; a++)
                {
                    for (int b = 0; b < 9; b++) ata[a, b] += row[a] * row[b];
                    atb[0, a] += row[a] * res[i].r; atb[1, a] += row[a] * res[i].g; atb[2, a] += row[a] * res[i].b;
                }
            }
            var sol = new double[3, 9];
            for (int c = 0; c < 3; c++)
            {
                var m = new double[9, 10];
                for (int a = 0; a < 9; a++) { for (int b = 0; b < 9; b++) m[a, b] = ata[a, b]; m[a, 9] = atb[c, a]; }
                for (int p = 0; p < 9; p++)
                {
                    int best = p;
                    for (int q = p + 1; q < 9; q++) if (Math.Abs(m[q, p]) > Math.Abs(m[best, p])) best = q;
                    for (int k = 0; k < 10; k++) { var tmp = m[p, k]; m[p, k] = m[best, k]; m[best, k] = tmp; }
                    double piv = m[p, p];
                    if (Math.Abs(piv) < 1e-12) continue;
                    for (int k = p; k < 10; k++) m[p, k] /= piv;
                    for (int q = 0; q < 9; q++)
                    {
                        if (q == p) continue;
                        double f = m[q, p];
                        if (f == 0) continue;
                        for (int k = p; k < 10; k++) m[q, k] -= f * m[p, k];
                    }
                }
                for (int a = 0; a < 9; a++) sol[c, a] = m[a, 9];
            }
            for (int a = 0; a < 9; a++) outPoly[a] = new Vector4((float)sol[0, a], (float)sol[1, a], (float)sol[2, a], 0f);
        }

        internal static void Basis(Vector3 n, double[] b)
        {
            b[0] = 1; b[1] = n.x; b[2] = n.y; b[3] = n.z; b[4] = n.x * n.y; b[5] = n.y * n.z; b[6] = n.x * n.z; b[7] = n.z * n.z; b[8] = n.x * n.x - n.y * n.y;
        }

        internal static Color EvalPoly(Vector3 n)
        {
            var b = new double[9];
            Basis(n, b);
            double r = 0, g = 0, bl = 0;
            for (int a = 0; a < 9; a++) { r += shPoly[a].x * b[a]; g += shPoly[a].y * b[a]; bl += shPoly[a].z * b[a]; }
            return new Color((float)r, (float)g, (float)bl);
        }

        internal static Color SunColor()
        {
            if (sun == null) return Color.black;
            Color c = GraphicsSettings.lightsUseLinearIntensity ? sun.color.linear * sun.intensity : (sun.color * sun.intensity).linear;
            if (sun.useColorTemperature && GraphicsSettings.lightsUseColorTemperature) c *= Mathf.CorrelatedColorTemperatureToRGB(sun.colorTemperature);
            return c;
        }

        // ---------------------------------------------------------------------------------------------- per camera
        static bool Wanted(Camera cam)
        {
            if (cam == null || level == null || !level.Built) return false;
            if (cam.cameraType != CameraType.Game && cam.cameraType != CameraType.VR) return false;
            if (cam.orthographic || (cam.cullingMask & (1 << LevelBuilderLayer)) == 0) return false;
            return true;
        }

        const int LevelBuilderLayer = 3;   // the level's renderers (H3VR2's "Environment" layer)

        static void OnBeginCamera(ScriptableRenderContext ctx, Camera cam)
        {
            try
            {
                if (!Wanted(cam)) return;
                if (!cam.TryGetComponent<UniversalAdditionalCameraData>(out var data) || data.renderType != CameraRenderType.Base || data.scriptableRenderer == null) { CamerasSkipped++; return; }
                if (cam.stereoEnabled && XRSettings.stereoRenderingMode != XRSettings.StereoRenderingMode.MultiPass)
                {
                    if (StereoNote.Length == 0)
                    {
                        StereoNote = $"stereo mode {XRSettings.stereoRenderingMode}: only multi-pass stereo is supported; shadows and AO are not drawn in the headset";
                        Plugin.Log.LogWarning("[F45] " + StereoNote);
                    }
                    return;
                }
                bool drawMap = false;
                if (ShadowsOn && sun != null)
                {
                    drawMap = F45ShadowFit.Prepare(ctx, cam, sun, Cascades, Distance, TileSize, AtlasW, AtlasH);
                    if (!F45ShadowFit.Valid) return;
                }
                pass.Setup(drawMap, ShadowsOn, AoOn, resolveMat, aoMat, shadowRT, shadowHandle, shPoly, SunColor(), sun != null ? -sun.transform.forward : Vector3.up, fogDensity);
                pass.normalsMat = ShadowsOn ? normalsMat : null;
                data.scriptableRenderer.EnqueuePass(pass);
                if (loggedCameras.Add(cam.GetInstanceID()))
                {
                    LastCameraInfo = $"camera '{cam.name}' ({cam.cameraType}, stereo {cam.stereoEnabled}, {cam.pixelWidth}x{cam.pixelHeight}, MSAA {cam.allowMSAA}, HDR {cam.allowHDR}, post {data.renderPostProcessing})";
                    Plugin.Log.LogInfo("[F45] shading on " + LastCameraInfo);
                }
            }
            catch (Exception e)
            {
                LastError = e.ToString();
                Plugin.Log.LogError("[F45] shading stopped after an error (the level stays as without it): " + e);
                Stop("error: " + e.Message);
            }
        }

        internal static void NoteError(string where, Exception e)
        {
            if (LastError == null) Plugin.Log.LogError($"[F45] shading: {where}: {e}");
            LastError = where + ": " + e.Message;
        }
    }

    /// <summary>the sun's cascade fit, cull, and matrices for the camera being drawn; reused for the second eye and
    /// for other cameras close to the first one in the same frame</summary>
    internal static class F45ShadowFit
    {
        internal static bool Valid;
        internal static int Count, Frame = -1;
        static Vector3 fitPos, fitFwd; static float fitK; static int fitCam;
        internal static readonly Matrix4x4[] CasterVP = new Matrix4x4[4];
        internal static readonly Matrix4x4[] WorldToShadow = new Matrix4x4[4];
        internal static readonly Vector4[] Spheres = new Vector4[4];
        internal static readonly Vector4[] Bias = new Vector4[4];
        internal static readonly Rect[] Viewports = new Rect[4];
        internal static readonly float[] TexelWorld = new float[4];
        internal static readonly CullingResults[] Culls = new CullingResults[4];
        static readonly Plane[] planes = new Plane[5];
        /// <summary>3.8: each cascade's caster culling planes of the last fit (the benchmark counts the casters inside them)</summary>
        internal static readonly Plane[][] CascadePlanes = { new Plane[5], new Plane[5], new Plane[5], new Plane[5] };
        internal static Vector4 LightDir;
        internal static int CasterMask;
        internal static readonly ShaderTagId DepthOnly = new ShaderTagId("DepthOnly");

        internal static void Invalidate() { Valid = false; Frame = -1; }

        /// <returns>true when this camera has to draw the map (a new fit); false when the map of this frame is reused</returns>
        internal static bool Prepare(ScriptableRenderContext ctx, Camera cam, Light sun, int count, float distance, int tile, int atlasW, int atlasH)
        {
            Vector3 pos = cam.transform.position, fwd = cam.transform.forward;
            float k = TanExtent(cam);
            if (Valid && Frame == Time.frameCount && (cam.GetInstanceID() == fitCam || ((pos - fitPos).sqrMagnitude < 0.0625f && Vector3.Dot(fwd, fitFwd) > 0.995f && Mathf.Abs(k - fitK) < 0.05f)))
                return false;
            Valid = false;
            Frame = Time.frameCount; fitPos = pos; fitFwd = fwd; fitK = k; fitCam = cam.GetInstanceID();
            Count = count;
            Quaternion rot = sun.transform.rotation;
            Vector3 right = rot * Vector3.right, up = rot * Vector3.up, lfwd = rot * Vector3.forward;
            LightDir = -lfwd;
            // light view: x right, y up, looking along the light (Unity's view space looks down -z)
            var view = Matrix4x4.identity;
            view.SetRow(0, new Vector4(right.x, right.y, right.z, 0f));
            view.SetRow(1, new Vector4(up.x, up.y, up.z, 0f));
            view.SetRow(2, new Vector4(-lfwd.x, -lfwd.y, -lfwd.z, 0f));
            // H3VR's split ratios (GM.RefreshQuality): 4 cascades 0.0159 / 0.173 / 0.42, 2 cascades 0.1, of the distance
            float near = Mathf.Max(cam.nearClipPlane, 0.01f);
            var s4 = F45Graphics.Cascade4Split;
#if !RELEASE
            if (F45Shading.ShotSplit.HasValue) s4 = F45Shading.ShotSplit.Value;
#endif
            Span4 splits = count == 4 ? new Span4(0f, s4.x, s4.y, s4.z, 1f)
                         : count == 2 ? new Span4(0f, F45Graphics.Cascade2Split, 1f, 1f, 1f) : new Span4(0f, 1f, 1f, 1f, 1f);
            CasterMask = cam.cullingMask & ~(1 << 5);   // not the UI layer
            if (!cam.TryGetCullingParameters(false, out var cp)) return false;
            for (int i = 0; i < 4; i++)
            {
                if (i >= count) { Spheres[i] = new Vector4(0f, -1e9f, 0f, 0f); continue; }
                float a = Mathf.Max(near, splits[i] * distance), b = splits[i + 1] * distance;
                // the smallest sphere around the view-frustum slice [a, b] (corners at k x depth from the axis): Unity's
                // "stable fit", so the cascade does not change size when the head turns
                float zc = Mathf.Min((a + b) * (1f + k * k) * 0.5f, b);
                float r = Mathf.Sqrt(Mathf.Max((zc - a) * (zc - a) + k * k * a * a, (b - zc) * (b - zc) + k * k * b * b));
                Vector3 c = pos + fwd * zc;
                // a margin of two texels keeps the 5-texel filter inside the cascade's own tile
                float half = r * tile / (tile - 4f);
                float texel = 2f * half / tile;
                Vector3 lc = view.MultiplyPoint3x4(c);     // light space (z = minus distance along the light)
                float cx = Mathf.Round(lc.x / texel) * texel, cy = Mathf.Round(lc.y / texel) * texel;   // texel snapping: no shimmer
                float depthAlong = -lc.z;                 // distance along the light direction
                float zNear = depthAlong - r, zFar = depthAlong + r;
                var proj = Matrix4x4.Ortho(cx - half, cx + half, cy - half, cy + half, zNear, zFar);
                CasterVP[i] = GL.GetGPUProjectionMatrix(proj, true) * view;
                // sampling transform as URP builds it: z reversed by hand where the GPU uses reversed depth, then
                // [-1,1] -> [0,1], then into the cascade's tile of the atlas
                var sp = proj;
                if (SystemInfo.usesReversedZBuffer) { sp.m20 = -sp.m20; sp.m21 = -sp.m21; sp.m22 = -sp.m22; sp.m23 = -sp.m23; }
                var sb = Matrix4x4.identity;
                sb.m00 = 0.5f; sb.m11 = 0.5f; sb.m22 = 0.5f; sb.m03 = 0.5f; sb.m13 = 0.5f; sb.m23 = 0.5f;
                int ox = count == 4 ? (i % 2) * tile : count == 2 ? i * tile : 0;
                int oy = count == 4 ? (i / 2) * tile : 0;
                var slice = Matrix4x4.identity;
                slice.m00 = (float)tile / atlasW; slice.m03 = (float)ox / atlasW;
                slice.m11 = (float)tile / atlasH; slice.m13 = (float)oy / atlasH;
                WorldToShadow[i] = slice * sb * sp * view;
                Viewports[i] = new Rect(ox, oy, tile, tile);
                Spheres[i] = new Vector4(c.x, c.y, c.z, r * r);
                TexelWorld[i] = texel;
                Bias[i] = new Vector4(F45Graphics.DepthBiasTexels * texel, F45Graphics.NormalBiasTexels * texel, 0f, 0f);
                // cull: the cascade's box, open toward the sun (casters above it still cast; the caster shader
                // flattens them onto the near plane)
                planes[0] = new Plane(right, -(cx - half));
                planes[1] = new Plane(-right, cx + half);
                planes[2] = new Plane(up, -(cy - half));
                planes[3] = new Plane(-up, cy + half);
                planes[4] = new Plane(-lfwd, zFar);
                var p = cp;
                p.cullingOptions = CullingOptions.None;
                p.cullingMask = (uint)CasterMask;
                p.shadowDistance = 0f;
                p.cullingPlaneCount = 5;
                for (int j = 0; j < 5; j++) { p.SetCullingPlane(j, planes[j]); CascadePlanes[i][j] = planes[j]; }
                Culls[i] = ctx.Cull(ref p);
            }
            Valid = true;
            F45Shading.ShadowMapRenders++;
            return true;
        }

        // the larger half-extent of the camera's view (both eyes when stereo) at depth 1, as a radial (corner) value
        static float TanExtent(Camera cam)
        {
            float k = Extent(cam.projectionMatrix);
            if (cam.stereoEnabled)
            {
                k = Mathf.Max(k, Extent(cam.GetStereoProjectionMatrix(Camera.StereoscopicEye.Left)));
                k = Mathf.Max(k, Extent(cam.GetStereoProjectionMatrix(Camera.StereoscopicEye.Right)));
            }
            return k * 1.02f;
        }

        static float Extent(Matrix4x4 p)
        {
            if (Mathf.Abs(p.m00) < 1e-6f || Mathf.Abs(p.m11) < 1e-6f) return 1f;
            float x = (1f + Mathf.Abs(p.m02)) / Mathf.Abs(p.m00), y = (1f + Mathf.Abs(p.m12)) / Mathf.Abs(p.m11);
            return Mathf.Sqrt(x * x + y * y);
        }

        internal struct Span4
        {
            readonly float a, b, c, d, e;
            internal Span4(float a, float b, float c, float d, float e) { this.a = a; this.b = b; this.c = c; this.d = d; this.e = e; }
            internal float this[int i] => i == 0 ? a : i == 1 ? b : i == 2 ? c : i == 3 ? d : e;
        }
    }

    /// <summary>the RenderGraph pass: the shadow map (when this camera made a new fit), the ambient occlusion (half
    /// resolution, two blur passes), and the resolve onto the camera's color</summary>
    internal sealed class F45Pass : ScriptableRenderPass
    {
        static readonly int idDepth = Shader.PropertyToID("_F45Depth"), idEye = Shader.PropertyToID("_F45Eye"), idRayBase = Shader.PropertyToID("_F45RayBase"),
            idRayX = Shader.PropertyToID("_F45RayX"), idRayY = Shader.PropertyToID("_F45RayY"), idScreen = Shader.PropertyToID("_F45Screen"), idZ = Shader.PropertyToID("_F45ZParams"),
            idShadowMap = Shader.PropertyToID("_F45ShadowMap"), idW2S = Shader.PropertyToID("_F45WorldToShadow"), idSpheres = Shader.PropertyToID("_F45Spheres"),
            idTexel = Shader.PropertyToID("_F45ShadowTexel"), idSunColor = Shader.PropertyToID("_F45SunColor"), idSunDir = Shader.PropertyToID("_F45SunDir"),
            idSH = Shader.PropertyToID("_F45SH"), idAoParams = Shader.PropertyToID("_F45AoParams"), idFog = Shader.PropertyToID("_F45Fog"), idAoTex = Shader.PropertyToID("_F45AoTex"),
            idAoSrc = Shader.PropertyToID("_F45AoSrc"), idAoSetup = Shader.PropertyToID("_F45AoSetup"), idAoSize = Shader.PropertyToID("_F45AoSize"),
            idLightVP = Shader.PropertyToID("_F45LightVP"), idLightDir = Shader.PropertyToID("_F45LightDir"), idBias = Shader.PropertyToID("_F45Bias"),
            idNormalMode = Shader.PropertyToID("_F45NormalMode"), idFoliageN = Shader.PropertyToID("_F45FoliageN");

        bool drawMap, shadows, ao;
        Material resolveMat, aoMat;
        internal Material normalsMat;      // 3.7: the foliage normals pass (null: not drawn)
        RenderTexture shadowRT;
        RTHandle shadowHandle;
        Vector4[] shPoly;
        Color sunColor;
        Vector3 sunDir;
        float fog;
        readonly MaterialPropertyBlock mpbResolve = new MaterialPropertyBlock(), mpbAo = new MaterialPropertyBlock(), mpbBlurH = new MaterialPropertyBlock(), mpbBlurV = new MaterialPropertyBlock();
        // static (3.8): the benchmark reads their timings (ProfilingSampler recording, where the player supports it)
        internal static readonly ProfilingSampler samplerMap = new ProfilingSampler("F45 sun shadow map"), samplerAo = new ProfilingSampler("F45 ambient occlusion"), samplerResolve = new ProfilingSampler("F45 shadow and AO resolve");
        internal static string TargetInfo = "";
        internal static float AoRadius = 0.25f, AoThickness = 2f, AoIntensity = 0.5f;
#pragma warning disable CS0649   // set only by the self-test and benchmark, which the release build leaves out
        /// <summary>self-test only: 1 = the resolve uses 3.1's pixel normals everywhere (3.4), 2 = it marks the pixels that
        /// fall back to them in magenta (3.5)</summary>
        internal static int NormalMode;
        internal static bool PixelNormalsByDefault => Plugin.CfgShadowNormals != null && Plugin.CfgShadowNormals.Value == "Pixel";
        /// <summary>self-test only (3.7): the foliage normals are not drawn, for the comparison picture</summary>
        internal static bool FoliageNormalsOff;
        /// <summary>benchmark only (3.8): the shadow map's caster draws are skipped (the map keeps its last content), to
        /// split the shadows' cost into the map and the rest</summary>
        internal static bool SkipCasterDraws;
        /// <summary>benchmark only (3.8.2): the resolve is not drawn (the depth texture, the map, and the foliage normals still
        /// are), to measure the resolve alone</summary>
        internal static bool SkipResolve;
#pragma warning restore CS0649

        /// <summary>3.8: the casters sorted by material (false: 3.7's unsorted order, for the before/after comparison)</summary>
        internal static bool SortCasters = true;
        internal static int FoliageNormalDraws, FoliageNormalExecuted, FoliageNormalUnbound;
        internal static readonly ProfilingSampler samplerNormals = new ProfilingSampler("F45 foliage normals");

        sealed class NormalsData
        {
            internal RendererListHandle list;
        }

        internal F45Pass()
        {
            renderPassEvent = RenderPassEvent.AfterRenderingSkybox;
            ConfigureInput(ScriptableRenderPassInput.Depth);
        }

        internal void Setup(bool drawMap, bool shadows, bool ao, Material resolveMat, Material aoMat, RenderTexture shadowRT, RTHandle shadowHandle, Vector4[] shPoly, Color sunColor, Vector3 sunDir, float fog)
        {
            this.drawMap = drawMap; this.shadows = shadows; this.ao = ao; this.resolveMat = resolveMat; this.aoMat = aoMat;
            this.shadowRT = shadowRT; this.shadowHandle = shadowHandle; this.shPoly = shPoly; this.sunColor = sunColor; this.sunDir = sunDir; this.fog = fog;
        }

        sealed class MapData
        {
            internal readonly RendererListHandle[] lists = new RendererListHandle[4];
            internal int count;
            internal Vector4 lightDir;
        }

        sealed class DrawData
        {
            internal Material mat;
            internal int shaderPass;
            internal MaterialPropertyBlock mpb;
            internal TextureHandle depth, src, foliage;
            internal bool hasFoliage, isResolve;
            internal Vector4 normalMode;
            internal int srcId;
            internal bool hasSrc;
        }

        public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
        {
            try { Record(renderGraph, frameData); }
            catch (Exception e) { F45Shading.NoteError("recording the pass", e); }
        }

        void Record(RenderGraph rg, ContextContainer frameData)
        {
            var res = frameData.Get<UniversalResourceData>();
            var cam = frameData.Get<UniversalCameraData>();
            if (resolveMat == null || !res.cameraDepthTexture.IsValid() || !res.activeColorTexture.IsValid()) return;
            TextureHandle map = shadows && shadowHandle != null ? rg.ImportTexture(shadowHandle) : TextureHandle.nullHandle;

            // 1. the sun's shadow map (when this camera made the fit of this frame)
            if (shadows && drawMap && map.IsValid() && F45ShadowFit.Valid && !SkipCasterDraws)
            {
                using (var b = rg.AddRasterRenderPass<MapData>("F45 sun shadow map", out var d, samplerMap))
                {
                    b.SetRenderAttachmentDepth(map, AccessFlags.Write);
                    d.count = F45ShadowFit.Count;
                    d.lightDir = F45ShadowFit.LightDir;
                    // 3.8: sorted by material and shader (OptimizeStateChanges, in CommonOpaque), so consecutive draws share
                    // their material binding: 3.7's unsorted list cost a SetPass call per draw (about 1,200 a frame on High).
                    // The map is the same: depth only, written with LEqual and no blending, so the order of the draws
                    // cannot change any texel
                    var sorting = new SortingSettings(cam.camera) { criteria = SortCasters ? SortingCriteria.CommonOpaque : SortingCriteria.None };
                    var ds = new DrawingSettings(F45ShadowFit.DepthOnly, sorting)
                    {
                        overrideShader = F45Shading.CasterShader, overrideShaderPassIndex = 0, perObjectData = PerObjectData.None,
                        enableDynamicBatching = false, enableInstancing = false,
                    };
                    var fs = new FilteringSettings(RenderQueueRange.opaque, F45ShadowFit.CasterMask);
                    for (int i = 0; i < d.count; i++)
                    {
                        d.lists[i] = rg.CreateRendererList(new RendererListParams(F45ShadowFit.Culls[i], ds, fs));
                        b.UseRendererList(d.lists[i]);
                    }
                    b.AllowPassCulling(false);
                    b.AllowGlobalStateModification(true);
                    b.SetRenderFunc(static (MapData d, RasterGraphContext c) =>
                    {
                        c.cmd.ClearRenderTarget(true, false, Color.clear);
                        c.cmd.SetGlobalVector(idLightDir, d.lightDir);
                        for (int i = 0; i < d.count; i++)
                        {
                            c.cmd.SetViewport(F45ShadowFit.Viewports[i]);
                            c.cmd.SetGlobalMatrix(idLightVP, F45ShadowFit.CasterVP[i]);
                            c.cmd.SetGlobalVector(idBias, F45ShadowFit.Bias[i]);
                            c.cmd.DrawRendererList(d.lists[i]);
                        }
                    });
                }
            }

            // the eye: world rays from this eye's own matrices (multi-pass stereo renders each eye separately)
            Matrix4x4 view = cam.GetViewMatrix(), proj = cam.GetProjectionMatrix();
            Matrix4x4 c2w = view.inverse;
            Vector3 eye = c2w.GetColumn(3);
            Vector3 rayBase = c2w.MultiplyVector(new Vector3(proj.m02 / proj.m00, proj.m12 / proj.m11, -1f));
            Vector3 rayX = c2w.MultiplyVector(new Vector3(1f / proj.m00, 0f, 0f));
            Vector3 rayY = c2w.MultiplyVector(new Vector3(0f, 1f / proj.m11, 0f));
            float n = proj.m23 / (proj.m22 - 1f), f = Mathf.Abs(proj.m22 + 1f) > 1e-7f ? proj.m23 / (proj.m22 + 1f) : 1e7f;
            var zp = SystemInfo.usesReversedZBuffer ? new Vector4(1f / n - 1f / f, 1f / f, 0f, 0f) : new Vector4(1f / f - 1f / n, 1f / n, 0f, 1f);
            zp.z = SystemInfo.graphicsUVStartsAtTop && res.isActiveTargetBackBuffer ? -1f : 1f;
            var td = cam.cameraTargetDescriptor;
            int w = Mathf.Max(1, td.width), h = Mathf.Max(1, td.height);
            var screen = new Vector4(w, h, 1f / w, 1f / h);
            if (TargetInfo.Length == 0 || (Time.frameCount & 255) == 0)
                TargetInfo = $"{cam.camera.name}: {w}x{h}, MSAA {td.msaaSamples}, back buffer {res.isActiveTargetBackBuffer}, ndc.y sign {zp.z}, reversed z {SystemInfo.usesReversedZBuffer}, near {n:G3} far {f:G4}";
            SetEye(mpbResolve, eye, rayBase, rayX, rayY, screen, zp);
            if (ao)
            {
                SetEye(mpbAo, eye, rayBase, rayX, rayY, screen, zp);
                SetEye(mpbBlurH, eye, rayBase, rayX, rayY, screen, zp);
                SetEye(mpbBlurV, eye, rayBase, rayX, rayY, screen, zp);
            }

            // 2. ambient occlusion at half resolution, then a depth-aware blur in two passes
            TextureHandle aoTex = TextureHandle.nullHandle;
            int hw = (w + 1) / 2, hh = (h + 1) / 2;
            if (ao && aoMat != null)
            {
                var desc = new TextureDesc(hw, hh) { format = GraphicsFormat.R16G16_SFloat, name = "F45 AO", clearBuffer = false, filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
                var a1 = rg.CreateTexture(desc);
                desc.name = "F45 AO blur";
                var a2 = rg.CreateTexture(desc);
                mpbAo.SetVector(idAoSetup, new Vector4(proj.m11 * h * 0.5f, AoRadius, AoThickness, 0.08f * h));
                var size = new Vector4(hw, hh, 1f, 0f);
                mpbBlurH.SetVector(idAoSize, size);
                mpbBlurV.SetVector(idAoSize, new Vector4(hw, hh, 0f, 1f));
                FullScreen(rg, "F45 AO", aoMat, 0, mpbAo, a1, res.cameraDepthTexture, TextureHandle.nullHandle, 0, samplerAo);
                FullScreen(rg, "F45 AO blur H", aoMat, 1, mpbBlurH, a2, res.cameraDepthTexture, a1, idAoSrc, samplerAo);
                FullScreen(rg, "F45 AO blur V", aoMat, 1, mpbBlurV, a1, res.cameraDepthTexture, a2, idAoSrc, samplerAo);
                aoTex = a1;
                F45Shading.AoDraws++;
            }

            // 3a. 3.7: the foliage's mesh normals (and eye depth), for the resolve (F45Normals.shader)
            TextureHandle foliageN = TextureHandle.nullHandle;
            // 3.8.7: not in the headset (3.7's pass was never seen there before release, and shadows showed ghost
            // outlines around things in front of them; the desktop pictures are clean). Debug.FoliageNormalsInHeadset
            // turns it back on for a comparison.
            bool headset = cam.camera.stereoEnabled || cam.xr.enabled;
            if (shadows && normalsMat != null && !FoliageNormalsOff && !(headset && !Plugin.CfgFoliageNormalsInHeadset.Value))
            {
                var rd = frameData.Get<UniversalRenderingData>();
                var ndesc = new TextureDesc(w, h) { format = GraphicsFormat.R16G16B16A16_SFloat, name = "F45 foliage normals", clearBuffer = true, clearColor = Color.clear, filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
                foliageN = rg.CreateTexture(ndesc);
                var ddesc = new TextureDesc(w, h) { format = GraphicsFormat.D32_SFloat, name = "F45 foliage depth", clearBuffer = true, filterMode = FilterMode.Point };
                var fdepth = rg.CreateTexture(ddesc);
                using (var b = rg.AddRasterRenderPass<NormalsData>("F45 foliage normals", out var nd, samplerNormals))
                {
                    var sorting = new SortingSettings(cam.camera) { criteria = SortingCriteria.CommonOpaque };
                    var ds = new DrawingSettings(F45ShadowFit.DepthOnly, sorting)
                    {
                        overrideShader = F45Shading.NormalsShader, overrideShaderPassIndex = 0, perObjectData = PerObjectData.None,
                        enableDynamicBatching = false, enableInstancing = false,
                    };
                    // Pixel normals (the default): the props' mesh normals only. Surface: the foliage's too, as in 3.7.
                    uint layers = PixelNormalsByDefault ? F45Shading.PropLayerBit : (F45Shading.FoliageLayerBit | F45Shading.PropLayerBit);
                    var fs = new FilteringSettings(RenderQueueRange.opaque, cam.camera.cullingMask, layers);
                    nd.list = rg.CreateRendererList(new RendererListParams(rd.cullResults, ds, fs));
                    b.UseRendererList(nd.list);
                    b.SetRenderAttachment(foliageN, 0, AccessFlags.Write);
                    b.SetRenderAttachmentDepth(fdepth, AccessFlags.Write);
                    b.AllowPassCulling(false);
                    b.SetRenderFunc(static (NormalsData d, RasterGraphContext c) =>
                    {
                        c.cmd.ClearRenderTarget(true, true, Color.clear);
                        c.cmd.DrawRendererList(d.list);
                        FoliageNormalExecuted++;
                    });
                }
                FoliageNormalDraws++;
            }

            // 3. the resolve onto the camera's color (after the opaques and the sky, before the transparents)
            mpbResolve.SetVectorArray(idSH, shPoly);
            mpbResolve.SetVector(idSunColor, sunColor);
            mpbResolve.SetVector(idSunDir, new Vector4(sunDir.x, sunDir.y, sunDir.z, 1f));
            mpbResolve.SetVector(idFog, new Vector4(fog, Mathf.Max(1, td.msaaSamples), 0f, 0f));
            mpbResolve.SetVector(idAoParams, new Vector4(AoIntensity, hw, hh, 0f));
            if (shadows && shadowRT != null)
            {
                mpbResolve.SetTexture(idShadowMap, shadowRT);
                mpbResolve.SetMatrixArray(idW2S, F45ShadowFit.WorldToShadow);
                mpbResolve.SetVectorArray(idSpheres, F45ShadowFit.Spheres);
                mpbResolve.SetVector(idTexel, new Vector4(1f / shadowRT.width, 1f / shadowRT.height, 10f / F45Shading.Distance, -9f));
            }
            if (SkipResolve) return;
            using (var b = rg.AddRasterRenderPass<DrawData>("F45 shadow and AO resolve", out var d, samplerResolve))
            {
                b.SetRenderAttachment(res.activeColorTexture, 0, AccessFlags.ReadWrite);
                d.depth = res.cameraDepthTexture;
                b.UseTexture(d.depth, AccessFlags.Read);
                if (map.IsValid()) b.UseTexture(map, AccessFlags.Read);
                d.hasSrc = aoTex.IsValid();
                if (d.hasSrc) { d.src = aoTex; d.srcId = idAoTex; b.UseTexture(aoTex, AccessFlags.Read); }
                // 3.7.1: every field set on every use (RenderGraph pools pass data: 3.7.0 left a resolve's hasFoliage on an
                // AO pass's reused DrawData, whose stale handle gave SetTexture a null and failed the frame's whole graph)
                d.isResolve = true;
                d.hasFoliage = foliageN.IsValid();
                d.foliage = d.hasFoliage ? foliageN : TextureHandle.nullHandle;
                if (d.hasFoliage) b.UseTexture(foliageN, AccessFlags.Read);
                // 3.8.10: Graphics.ShadowNormals = Pixel (the default) is mode 1, the resolve as it was up to 3.3: pixel
                // normals everywhere, no foliage normals. The self-test's own modes still take precedence.
                int mode = NormalMode != 0 ? NormalMode : (PixelNormalsByDefault ? 1 : 0);
                d.normalMode = new Vector4(mode, d.hasFoliage && NormalMode == 0 ? 1f : 0f, 0f, 0f);
                d.mat = resolveMat; d.shaderPass = 0; d.mpb = mpbResolve;
                // 3.8.8: always at full rate. RETUBED's foveated rendering gives the scene passes around this one a
                // shading rate image; where it reached this pass too, the shadow factor was worked out once per 2x2 or
                // 4x4 pixels away from where the player looks, and every edge in front of a shadow got a ring that did
                // not fit its outline. The image's rate is ignored here (Keep), the base rate is one fragment a pixel.
                b.SetShadingRateFragmentSize(ShadingRateFragmentSize.FragmentSize1x1);
                b.SetShadingRateCombiner(ShadingRateCombinerStage.Primitive, ShadingRateCombiner.Keep);
                b.SetShadingRateCombiner(ShadingRateCombinerStage.Fragment, ShadingRateCombiner.Keep);
                b.AllowPassCulling(false);
                b.SetRenderFunc(static (DrawData d, RasterGraphContext c) => Draw(d, c));
            }
            F45Shading.ResolveDraws++;
        }

        static void SetEye(MaterialPropertyBlock m, Vector3 eye, Vector3 rayBase, Vector3 rayX, Vector3 rayY, Vector4 screen, Vector4 zp)
        {
            m.SetVector(idEye, eye); m.SetVector(idRayBase, rayBase); m.SetVector(idRayX, rayX); m.SetVector(idRayY, rayY);
            m.SetVector(idScreen, screen); m.SetVector(idZ, zp);
        }

        static void FullScreen(RenderGraph rg, string name, Material mat, int shaderPass, MaterialPropertyBlock mpb, TextureHandle target, TextureHandle depth, TextureHandle src, int srcId, ProfilingSampler sampler)
        {
            using (var b = rg.AddRasterRenderPass<DrawData>(name, out var d, sampler))
            {
                b.SetRenderAttachment(target, 0, AccessFlags.Write);
                d.depth = depth;
                b.UseTexture(depth, AccessFlags.Read);
                d.hasSrc = src.IsValid();
                if (d.hasSrc) { d.src = src; d.srcId = srcId; b.UseTexture(src, AccessFlags.Read); }
                d.isResolve = false; d.hasFoliage = false; d.foliage = TextureHandle.nullHandle; d.normalMode = Vector4.zero;
                d.mat = mat; d.shaderPass = shaderPass; d.mpb = mpb;
                b.AllowPassCulling(false);
                b.SetRenderFunc(static (DrawData d, RasterGraphContext c) => Draw(d, c));
            }
        }

        static void Draw(DrawData d, RasterGraphContext c)
        {
            RTHandle depth = d.depth;
            d.mpb.SetTexture(idDepth, depth);
            if (d.hasSrc) { RTHandle s = d.src; d.mpb.SetTexture(d.srcId, s); }
            if (d.isResolve)
            {
                // the foliage normals only when their target is really there; otherwise 3.6's path (mode y 0) and a
                // defined texture bound
                RTHandle f = d.hasFoliage ? (RTHandle)d.foliage : null;
                Texture ft = f != null ? f.rt : null;
                var nm = d.normalMode;
                if (f != null && ft != null) d.mpb.SetTexture(idFoliageN, f);
                else
                {
                    if (d.hasFoliage) FoliageNormalUnbound++;
                    d.mpb.SetTexture(idFoliageN, Texture2D.blackTexture);
                    nm.y = 0f;
                }
                d.mpb.SetVector(idNormalMode, nm);
            }
            c.cmd.DrawProcedural(Matrix4x4.identity, d.mat, d.shaderPass, MeshTopology.Triangles, 3, 1, d.mpb);
        }
    }
}
