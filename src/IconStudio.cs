// F45-Redux 4.3: the light the Vendo pictures are drawn in (VendoFlinger.MakeIcon, VendoLights.MakeIcon).
//
// The pictures were lit through light-probe values given to each renderer (LightProbeUsage.CustomProvided). The game
// does not use those values, so a picture took whatever light the level had: fine under a level's sun, black in the
// Indoor Range. The studio is self-sufficient instead: a key and a fill light that exist for the picture only, its own
// ambient light and gray reflection set in RenderSettings, the level's lights switched off, and the camera rendered by
// hand inside that one call. Everything is put back before the call returns, so no frame the player sees has the
// studio's settings, and a picture is the same in every level.
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace F45Redux
{
    internal sealed class IconStudio
    {
        // drawn at twice the size and averaged down (a camera rendered by hand gets no multisampling here)
        internal const int Supersample = 2;
        internal const float KeyIntensity = 1.15f, FillIntensity = 0.45f;
        internal static readonly Color KeyColor = new Color(1f, 0.97f, 0.92f), FillColor = new Color(0.85f, 0.9f, 1f);
        internal static string LastLighting = "not used yet";

        internal readonly Cubemap Cube;
        readonly Light key, fill;
        readonly int layer;
        readonly float reflection;

        /// <summary>keyFrom: where the key light stands, seen from the item. highlight: a soft highlight toward the key
        /// light in the reflection (metal), at full strength; without it the reflection is a dim gray</summary>
        internal IconStudio(Transform parent, Vector3 keyFrom, bool highlight, int layer)
        {
            this.layer = layer;
            keyFrom.Normalize();
            reflection = highlight ? 1f : 0.35f;
            Cube = StudioCube(keyFrom, highlight);
            var fillFrom = new Vector3(-keyFrom.x, Mathf.Max(0.15f, keyFrom.y * 0.35f), -keyFrom.z).normalized;
            key = StudioLight(parent, "F45 icon key light", keyFrom, KeyColor, KeyIntensity);
            fill = StudioLight(parent, "F45 icon fill light", fillFrom, FillColor, FillIntensity);
        }

        /// <summary>a renderer of the picture's model: the studio's ambient light and reflection, not the level's</summary>
        internal static void Prepare(Renderer r)
        {
            r.lightProbeUsage = LightProbeUsage.Off;
            r.reflectionProbeUsage = ReflectionProbeUsage.BlendProbesAndSkybox;
            r.renderingLayerMask |= 1u;
            r.shadowCastingMode = ShadowCastingMode.Off;
            r.receiveShadows = false;
        }

        internal static RenderTexture Target(string name)
        {
            var rt = new RenderTexture(VendoFlinger.IconW * Supersample, VendoFlinger.IconH * Supersample, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB) { name = name };
            rt.Create();
            return rt;
        }

        /// <summary>the camera's settings for a picture rendered by hand into rt</summary>
        internal static void Setup(Camera cam, RenderTexture rt, float aspect, int layer)
        {
            cam.enabled = false;
            cam.stereoTargetEye = StereoTargetEyeMask.None;
            cam.orthographic = true;
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0f, 0f, 0f, 0f);
            cam.cullingMask = 1 << layer;
            cam.allowHDR = false; cam.allowMSAA = false;
            cam.targetTexture = rt;
            cam.aspect = aspect;                // after the target: kept as set, not the texture's 2:1
            var data = cam.gameObject.AddComponent<UniversalAdditionalCameraData>();
            data.renderPostProcessing = false;
            data.renderShadows = false;
            data.antialiasing = AntialiasingMode.None;
            data.requiresColorOption = CameraOverrideOption.Off;
            data.requiresDepthOption = CameraOverrideOption.Off;
        }

        /// <summary>renders the camera once inside the studio and returns the picture at 1024 x 512</summary>
        internal Color32[] Shoot(Camera cam, RenderTexture rt)
        {
            var off = new List<Light>();
            var ambient = RenderSettings.ambientProbe;
            var ambientMode = RenderSettings.ambientMode;
            var ambientIntensity = RenderSettings.ambientIntensity;
            var sun = RenderSettings.sun;
            var reflMode = RenderSettings.defaultReflectionMode;
            var reflTex = RenderSettings.customReflectionTexture;
            var reflIntensity = RenderSettings.reflectionIntensity;
            bool fog = RenderSettings.fog;
            var prev = RenderTexture.active;
            Texture2D t = null;
            try
            {
                foreach (var l in UnityEngine.Object.FindObjectsByType<Light>(FindObjectsSortMode.None))
                    if (l != null && l != key && l != fill && l.enabled && (l.cullingMask & (1 << layer)) != 0) { l.enabled = false; off.Add(l); }
                var sh = new SphericalHarmonicsL2();
                sh.AddAmbientLight(new Color(0.36f, 0.36f, 0.37f));
                sh.AddDirectionalLight(Vector3.up, new Color(0.22f, 0.22f, 0.23f), 1f);
                RenderSettings.ambientMode = AmbientMode.Custom;
                RenderSettings.ambientProbe = sh;
                RenderSettings.ambientIntensity = 1f;
                key.enabled = true;
                fill.enabled = true;
                RenderSettings.sun = key;
                RenderSettings.defaultReflectionMode = DefaultReflectionMode.Custom;
                RenderSettings.customReflectionTexture = Cube;
                RenderSettings.reflectionIntensity = reflection;
                RenderSettings.fog = false;
                string how;
                var req = new UniversalRenderPipeline.SingleCameraRequest { destination = rt };
                if (RenderPipeline.SupportsRenderRequest(cam, req)) { RenderPipeline.SubmitRenderRequest(cam, req); how = "a single-camera request"; }
                else { cam.targetTexture = rt; cam.Render(); how = "Camera.Render"; }
                LastLighting = $"studio lights on, {off.Count} light(s) of the level off for the picture, rendered by {how}";
                RenderTexture.active = rt;
                t = new Texture2D(rt.width, rt.height, TextureFormat.RGBA32, false);
                t.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0, false);
                t.Apply(false);
                return Halve(t.GetPixels32(), rt.width, rt.height);
            }
            finally
            {
                RenderTexture.active = prev;
                if (t != null) UnityEngine.Object.Destroy(t);
                key.enabled = false;
                fill.enabled = false;
                foreach (var l in off) if (l != null) l.enabled = true;
                RenderSettings.ambientMode = ambientMode;
                RenderSettings.ambientProbe = ambient;
                RenderSettings.ambientIntensity = ambientIntensity;
                RenderSettings.sun = sun;
                RenderSettings.defaultReflectionMode = reflMode;
                RenderSettings.customReflectionTexture = reflTex;
                RenderSettings.reflectionIntensity = reflIntensity;
                RenderSettings.fog = fog;
            }
        }

        internal void Dispose()
        {
            if (Cube != null) UnityEngine.Object.Destroy(Cube);
        }

        /// <summary>each Supersample x Supersample block averaged into one pixel (edges come out as multisampling leaves
        /// them: the color and the alpha averaged with the clear background)</summary>
        static Color32[] Halve(Color32[] src, int w, int h)
        {
            const int S = Supersample;
            int nw = w / S, nh = h / S;
            var outp = new Color32[nw * nh];
            for (int y = 0; y < nh; y++)
                for (int x = 0; x < nw; x++)
                {
                    int r = 0, g = 0, b = 0, a = 0;
                    for (int dy = 0; dy < S; dy++)
                        for (int dx = 0; dx < S; dx++)
                        {
                            var c = src[(y * S + dy) * w + x * S + dx];
                            r += c.r; g += c.g; b += c.b; a += c.a;
                        }
                    const int N = S * S;
                    outp[y * nw + x] = new Color32((byte)((r + N / 2) / N), (byte)((g + N / 2) / N), (byte)((b + N / 2) / N), (byte)((a + N / 2) / N));
                }
            return outp;
        }

        /// <summary>a directional light of the studio, switched off until Shoot, lighting the picture's layer only</summary>
        Light StudioLight(Transform parent, string name, Vector3 from, Color color, float intensity)
        {
            var go = new GameObject(name) { layer = layer };
            go.transform.SetParent(parent, false);
            go.transform.rotation = Quaternion.LookRotation(-from, Mathf.Abs(from.y) > 0.99f ? Vector3.forward : Vector3.up);
            var l = go.AddComponent<Light>();
            l.type = LightType.Directional;
            l.color = color;
            l.intensity = intensity;
            l.shadows = LightShadows.None;
            l.cullingMask = 1 << layer;
            l.renderingLayerMask = -1;
            l.enabled = false;
            return l;
        }

        /// <summary>the picture's reflection: 32 px faces, gray 0.25 below to 0.85 above, and with highlight a soft
        /// highlight toward the key light</summary>
        static Cubemap StudioCube(Vector3 key, bool highlight)
        {
            const int N = 32;
            var cube = new Cubemap(N, TextureFormat.RGBA32, false) { name = "F45 icon studio" };
            var px = new Color[N * N];
            for (int f = 0; f < 6; f++)
            {
                for (int y = 0; y < N; y++)
                    for (int x = 0; x < N; x++)
                    {
                        float u = (x + 0.5f) / N * 2f - 1f, v = (y + 0.5f) / N * 2f - 1f;
                        Vector3 dir;
                        switch (f)
                        {
                            case 0: dir = new Vector3(1f, -v, -u); break;
                            case 1: dir = new Vector3(-1f, -v, u); break;
                            case 2: dir = new Vector3(u, 1f, v); break;
                            case 3: dir = new Vector3(u, -1f, -v); break;
                            case 4: dir = new Vector3(u, -v, 1f); break;
                            default: dir = new Vector3(-u, -v, -1f); break;
                        }
                        dir.Normalize();
                        float g = 0.25f + 0.6f * Mathf.Clamp01(0.5f + 0.5f * dir.y) + (highlight ? 0.35f * Mathf.Pow(Mathf.Clamp01(Vector3.Dot(dir, key)), 8f) : 0f);
                        px[y * N + x] = new Color(g, g, g * 0.98f, 1f);
                    }
                cube.SetPixels(px, (CubemapFace)f);
            }
            cube.Apply(false, false);
            return cube;
        }
    }
}
