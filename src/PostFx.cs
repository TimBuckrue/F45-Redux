// Friendly 45 Range 3.1: the "Post Processing" setting. "H3VR" gives the two levels H3VR's own color grading and bloom
// (its three global PPv2 volumes Post_CC_Default_Aces_Hickock and Post_Bloom_Default, the same in both scenes);
// "H3VR2" leaves the game's picture as it is. notes\DESIGN.md 3.1, "Post-processing".
//
// How H3VR2 post-processes on PC (RETUBED): URP's standard post path on the headset camera (renderPostProcessing on,
// volume mask = layer 30 "PostProcessing"), LDR color grading (the URP asset's grading mode), and the game's own Gran
// Turismo tonemapper from URP's default volume profile (Tonemapping mode GT, a modified URP). The player ships the
// UberPost variants for ACES, GT, and Neutral, with and without bloom (LQ and HQ), and LutBuilderLdr.
//
// H3VR grades in PPv2's HDR mode: white balance, contrast, and saturation act on the scene's HDR values before ACES.
// URP's LDR mode applies them after its tonemapper, and that lifts black to about 24/255 and drains the color at night
// (round 1, measured offline from the self-test's pictures). So "H3VR" works in one of two ways:
//   exact (the bundle's grading shader is available): a pass right before URP's post-processing applies H3VR's
//     saturation and contrast in ACEScc and its white balance in ACEScg (Hidden/Friendly45/Grade); URP's volume then
//     only sets ACES, the exposure, and bloom, and leaves its own grading neutral. H3VR's contrast in log space turns
//     an exposure e into e^k, so URP's exposure is k x 1 EV = 0.85 EV, which makes the result equal to H3VR's order.
//   fitted (no bundle): URP's own grading with values fitted offline to H3VR's order: contrast -2.5, saturation 0,
//     exposure 0.85 EV, temperature +9.5 (3/255 mean error instead of 21/255 with H3VR's values taken literally).
// The night level's ambient (x3) and moon were tuned to H3VR's night pictures through H3VR2's tone curve; H3VR's tone
// curve shows the same scene values about 1.35 x brighter in the darks, so at night the exposure is lowered by 0.43 EV
// to keep that tuning. The day uses H3VR's own sun and ambient, so it is left as it is.
// One global Volume on the camera's volume layer, priority 9: above the default profile, below the game's pause-menu
// desaturation (10) and its fade (100), so both still work in the level. It lives in the level's scene and is
// destroyed on leaving, with its profile and the grading pass.
using System;
using System.Text;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.RenderGraphModule.Util;
using UnityEngine.Rendering.Universal;

namespace Friendly45Range
{
    internal static class F45PostFx
    {
        internal const float Priority = 9f;
        // H3VR's values (FVRSceneSettings Vol_CC / Vol_Bloom profiles, read from the player's H3VR install)
        internal const float H3PostExposure = 1f, H3Contrast = -15f, H3Saturation = 3f, H3Temperature = 9.5f, H3Tint = 0f;
        internal const float H3BloomIntensity = 1f, H3BloomThreshold = 1f, H3BloomSoftKnee = 0.5f, H3BloomDiffusion = 7f;
        // fitted URP values for the fallback (offline fit over the day and night pictures, DESIGN.md 3.1)
        internal const float FitContrast = -2.5f, FitSaturation = 0f, FitExposure = 0.85f;
        internal const float NightExposureOffset = -0.43f;   // log2(0.74): H3VR's tone curve vs H3VR2's in the darks

        static GameObject go;
        static VolumeProfile profile;
        static Material gradeMat;
        static F45GradePass gradePass;
        static bool hooked;
        internal static bool Exact;
        internal static Volume Active => go != null ? go.GetComponent<Volume>() : null;
        internal static int LiveProfiles => profile != null ? 1 : 0;
        internal static int LiveMaterials => gradeMat != null ? 1 : 0;
        internal static bool Hooked => hooked;
        internal static string Status = "off";
        internal static int BloomLevels, GradeDraws;
        internal static float BloomIntensity, BloomScatter, Exposure;

        internal static string Apply(LevelBuilder b)
        {
            if (b == null || !F45Graphics.H3vrPost) { Remove(b == null ? "no level" : "H3VR2 post-processing chosen"); Status = "H3VR2 (the game's own picture)"; return Status; }
            try
            {
                bool exact = F45Shading.GradeAvailable;
                if (go != null && exact != Exact) Remove("mode changed");
                if (go == null) Create(b, exact);
                Status = $"H3VR ({(Exact ? "exact: the bundle's grading pass in H3VR's order" : "fitted URP values: the bundle's grading pass is unavailable")}): global volume '{go.name}' on layer {go.layer} ({LayerMask.LayerToName(go.layer)}), priority {Priority}: ACES, exposure {Exposure:+0.00;-0.00} EV, " +
                         (Exact ? $"contrast {H3Contrast} and saturation +{H3Saturation} in ACEScc, temperature +{H3Temperature} in ACEScg (before ACES)" : $"contrast {FitContrast}, saturation {FitSaturation}, temperature +{H3Temperature} (after ACES)") +
                         $", bloom intensity {BloomIntensity:F3} (H3VR {H3BloomIntensity} over {BloomLevels} levels), scatter {BloomScatter:F2}";
            }
            catch (Exception e)
            {
                Plugin.Log.LogError("[Friendly45] H3VR post-processing could not be set up (the game's picture stays): " + e);
                Remove("failed");
                Status = "failed: " + e.Message;
            }
            return Status;
        }

        static void Create(LevelBuilder b, bool exact)
        {
            Exact = exact;
            bool night = b.Variant == "night";
            var head = b.HeadCamera;
            int layer = 30;
            if (head != null && head.TryGetComponent<UniversalAdditionalCameraData>(out var hd) && hd.volumeLayerMask.value != 0)
                for (int i = 0; i < 32; i++) if ((hd.volumeLayerMask.value & (1 << i)) != 0) { layer = i; break; }

            // bloom levels as H3VR's PPv2 computes them for the eye buffer: floor(log2(max side / 2) + diffusion - 10)
            int w = UnityEngine.XR.XRSettings.enabled && UnityEngine.XR.XRSettings.eyeTextureWidth > 0 ? UnityEngine.XR.XRSettings.eyeTextureWidth : (head != null ? head.pixelWidth : Screen.width);
            int h = UnityEngine.XR.XRSettings.enabled && UnityEngine.XR.XRSettings.eyeTextureHeight > 0 ? UnityEngine.XR.XRSettings.eyeTextureHeight : (head != null ? head.pixelHeight : Screen.height);
            BloomLevels = Mathf.Clamp(Mathf.FloorToInt(Mathf.Log(Mathf.Max(w, h) * 0.5f, 2f) + Mathf.Min(H3BloomDiffusion, 10f) - 10f), 1, 16);

            float k = 1f + H3Contrast / 100f;
            Exposure = (exact ? k * H3PostExposure : FitExposure) + (night ? NightExposureOffset : 0f);
            profile = ScriptableObject.CreateInstance<VolumeProfile>();
            profile.name = "F45 H3VR post-processing";
            profile.hideFlags = HideFlags.DontSave;
            var tm = profile.Add<Tonemapping>(false);
            tm.mode.Override(TonemappingMode.ACES);
            var ca = profile.Add<ColorAdjustments>(false);
            ca.postExposure.Override(Exposure);
            if (!exact)
            {
                ca.contrast.Override(FitContrast);
                ca.saturation.Override(FitSaturation);
                var wb = profile.Add<WhiteBalance>(false);
                wb.temperature.Override(H3Temperature);
                wb.tint.Override(H3Tint);
            }
            var bl = profile.Add<Bloom>(false);
            // PPv2: final bloom = (2^(intensity / 10) - 1) x the sum of all its levels; URP: intensity x a weighted mean of
            // its levels (weights 1 - s, s (1 - s), ...; s = lerp(0.05, 0.95, scatter)). Equal energy for a large bright
            // area: URP intensity = levels x (2^(1/10) - 1); scatter 0.83 (s = 0.80) spreads the weight over all levels.
            BloomIntensity = BloomLevels * (Mathf.Pow(2f, H3BloomIntensity / 10f) - 1f);
            BloomScatter = 0.83f;
            // both treat the threshold as a gamma-space value turned linear (1 -> 1). In exact mode URP's bloom sees the
            // graded values, where H3VR's threshold 1 has become 0.18 x (1 / 0.18)^k
            float thr = exact ? Mathf.LinearToGammaSpace(0.18f * Mathf.Pow(H3BloomThreshold / 0.18f, k)) : H3BloomThreshold;
            bl.threshold.Override(thr);
            bl.intensity.Override(BloomIntensity);
            bl.scatter.Override(BloomScatter);
            bl.tint.Override(Color.white);
            bl.clamp.Override(65472f);
            bl.highQualityFiltering.Override(false);           // H3VR: mobile optimized
            bl.dirtIntensity.Override(0f);
            bl.maxIterations.Override(Mathf.Clamp(BloomLevels, bl.maxIterations.min, bl.maxIterations.max));

            go = new GameObject("F45 H3VR post-processing") { layer = layer };
            go.transform.SetParent(b.transform, false);
            var v = go.AddComponent<Volume>();
            v.isGlobal = true;
            v.priority = Priority;
            v.weight = 1f;
            v.sharedProfile = profile;

            if (exact)
            {
                gradeMat = new Material(F45Shading.GradeShader) { name = "F45 H3VR grading", hideFlags = HideFlags.DontSave };
                SetGradeConstants(gradeMat, 1f + H3Saturation / 100f, k, H3Temperature, H3Tint);
                if (gradePass == null) gradePass = new F45GradePass();
                gradePass.Material = gradeMat;
                if (!hooked) { RenderPipelineManager.beginCameraRendering += OnBeginCamera; hooked = true; }
            }
            Plugin.Log.LogInfo("[Friendly45] post-processing: " + DescribeVolumes());
        }

        static void OnBeginCamera(ScriptableRenderContext ctx, Camera cam)
        {
            try
            {
                if (gradeMat == null || cam == null || (cam.cameraType != CameraType.Game && cam.cameraType != CameraType.VR)) return;
                if (!cam.TryGetComponent<UniversalAdditionalCameraData>(out var data) || !data.renderPostProcessing || data.renderType != CameraRenderType.Base || data.scriptableRenderer == null) return;
                if (go == null || (data.volumeLayerMask.value & (1 << go.layer)) == 0) return;   // only where the volume (ACES) applies
                data.scriptableRenderer.EnqueuePass(gradePass);
            }
            catch (Exception e)
            {
                Plugin.Log.LogError("[Friendly45] H3VR grading pass stopped after an error: " + e);
                Unhook();
            }
        }

        static void Unhook()
        {
            if (hooked) { RenderPipelineManager.beginCameraRendering -= OnBeginCamera; hooked = false; }
        }

        internal static void Remove(string why)
        {
            Unhook();
            if (gradeMat != null) { UnityEngine.Object.Destroy(gradeMat); gradeMat = null; }
            if (gradePass != null) gradePass.Material = null;
            if (go != null) { UnityEngine.Object.Destroy(go); go = null; }
            if (profile != null)
            {
                foreach (var c in profile.components) if (c != null) UnityEngine.Object.Destroy(c);
                UnityEngine.Object.Destroy(profile);
                profile = null;
            }
        }

        // ------------------------------------------------------------------------------------- H3VR's grading constants
        // the matrices from the color spaces' definitions: Rec.709 / sRGB primaries with the D65 white, ACES AP1 primaries
        // with the ACES white (x 0.32168, y 0.33767), Bradford chromatic adaptation between the two whites
        internal static void SetGradeConstants(Material m, float saturation, float contrast, float temperature, float tint)
        {
            var srgbToXyz = RgbToXyz(0.64f, 0.33f, 0.30f, 0.60f, 0.15f, 0.06f, 0.3127f, 0.3290f);
            var ap1ToXyz = RgbToXyz(0.713f, 0.293f, 0.165f, 0.830f, 0.128f, 0.044f, 0.32168f, 0.33767f);
            var cat = Bradford(Xyz(0.3127f, 0.3290f), Xyz(0.32168f, 0.33767f));
            var toAp1 = ap1ToXyz.inverse * cat * srgbToXyz;
            var fromAp1 = toAp1.inverse;
            // white balance as H3VR's PPv2 applies it: the game's own LMS coefficients for (temperature, tint), in the
            // CAT02 LMS space of linear Rec.709 values, applied to the AP1 values
            var cat02 = M3(0.7328f, 0.4296f, -0.1624f, -0.7036f, 1.6975f, 0.0061f, 0.0030f, 0.0136f, 0.9834f);
            var linToLms = cat02 * srgbToXyz;
            Vector3 c = ColorUtils.ColorBalanceToLMSCoeffs(temperature, tint);
            var wb = linToLms.inverse * M3(c.x, 0, 0, 0, c.y, 0, 0, 0, c.z) * linToLms;
            m.SetMatrix("_F45ToAP1", toAp1);
            m.SetMatrix("_F45FromAP1", fromAp1);
            m.SetMatrix("_F45WhiteBal", wb);
            m.SetVector("_F45GradeParams", new Vector4(saturation, contrast, ap1ToXyz.m10, ap1ToXyz.m11));
        }

        static Vector3 Xyz(float x, float y) => new Vector3(x / y, 1f, (1f - x - y) / y);

        static Matrix4x4 M3(float a, float b, float c, float d, float e, float f, float g, float h, float i)
        {
            var m = Matrix4x4.identity;
            m.m00 = a; m.m01 = b; m.m02 = c; m.m10 = d; m.m11 = e; m.m12 = f; m.m20 = g; m.m21 = h; m.m22 = i;
            return m;
        }

        static Matrix4x4 RgbToXyz(float rx, float ry, float gx, float gy, float bx, float by, float wx, float wy)
        {
            Vector3 r = Xyz(rx, ry), g = Xyz(gx, gy), b = Xyz(bx, by), w = Xyz(wx, wy);
            var p = M3(r.x, g.x, b.x, r.y, g.y, b.y, r.z, g.z, b.z);
            Vector3 s = p.inverse.MultiplyVector(w);
            return p * M3(s.x, 0, 0, 0, s.y, 0, 0, 0, s.z);
        }

        static Matrix4x4 Bradford(Vector3 srcWhite, Vector3 dstWhite)
        {
            var mb = M3(0.8951f, 0.2664f, -0.1614f, -0.7502f, 1.7135f, 0.0367f, 0.0389f, -0.0685f, 1.0296f);
            Vector3 s = mb.MultiplyVector(srcWhite), d = mb.MultiplyVector(dstWhite);
            return mb.inverse * M3(d.x / s.x, 0, 0, 0, d.y / s.y, 0, 0, 0, d.z / s.z) * mb;
        }

        /// <summary>every Volume in the loaded scenes (layer, global, priority, weight, overridden components), for the log</summary>
        internal static string DescribeVolumes()
        {
            var sb = new StringBuilder();
            var all = UnityEngine.Object.FindObjectsByType<Volume>(FindObjectsInactive.Include, FindObjectsSortMode.None);
            sb.Append($"{all.Length} volume(s):");
            foreach (var v in all)
            {
                if (v == null) continue;
                sb.Append($" [{v.name} layer {v.gameObject.layer} {(v.isGlobal ? "global" : "local")} priority {v.priority} weight {v.weight} {(v.isActiveAndEnabled ? "on" : "off")}:");
                var p = v.sharedProfile;
                if (p != null)
                    foreach (var c in p.components)
                    {
                        if (c == null || !c.active) continue;
                        int n = 0;
                        foreach (var prm in c.parameters) if (prm.overrideState) n++;
                        if (n > 0) sb.Append($" {c.GetType().Name}({n})");
                    }
                sb.Append(']');
            }
            return sb.ToString();
        }
    }

    /// <summary>H3VR's grading on the camera's HDR color just before URP's post-processing (RenderGraph: a blit into a
    /// new texture that then becomes the camera color, URP's documented pattern for a full-screen effect)</summary>
    internal sealed class F45GradePass : ScriptableRenderPass
    {
        internal Material Material;

        internal F45GradePass() { renderPassEvent = RenderPassEvent.BeforeRenderingPostProcessing; }

        public override void RecordRenderGraph(RenderGraph rg, ContextContainer frameData)
        {
            try
            {
                if (Material == null) return;
                var res = frameData.Get<UniversalResourceData>();
                if (res.isActiveTargetBackBuffer || !res.activeColorTexture.IsValid()) return;
                var src = res.activeColorTexture;
                var desc = rg.GetTextureDesc(src);
                desc.name = "F45 H3VR grading";
                desc.clearBuffer = false;
                desc.msaaSamples = MSAASamples.None;
                var dst = rg.CreateTexture(desc);
                rg.AddBlitPass(new RenderGraphUtils.BlitMaterialParameters(src, dst, Material, 0), "F45 H3VR grading");
                res.cameraColor = dst;
                F45PostFx.GradeDraws++;
            }
            catch (Exception e) { F45Shading.NoteError("recording the grading pass", e); }
        }
    }
}
