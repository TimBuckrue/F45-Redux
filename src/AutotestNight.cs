// Self-test, 3.3: Spooky 45's light as H3VR has it (notes\DESIGN.md 3.3), in the stage "night lighting and the Vendo
// lamp": the ambient as Unity shades it, the dark of unlit ground, the Vendo's lamp (H3VR's spot) with H3VR's values, its
// pool on the ground against a prediction from URP's light formula and H3VR's grading, and, for URP's spot light on the
// game's shader, a diagnosis of what URP did with it (route (a) of the 3.3 plan): its keywords, light counts and light
// data after the picture camera drew, the camera's own cull, the renderer and pipeline settings, a lit test cube with each
// kind of material, and, when nothing lights, the same pool with one setting changed at a time.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace F45Redux
{
    public partial class Autotest
    {
        // H3VR's grading (the exact mode: the mod's grading pass, ACES, +0.85 EV) for a gray surface: scene-linear value
        // -> display level (luma, 0-255), computed offline with the grading model verified against H3VR's own pictures
        // (DESIGN.md 3.1); log-spaced
        static readonly float[] ToneX = { 0.0002f, 0.00029722f, 0.00044168f, 0.00065638f, 0.00097543f, 0.0014496f, 0.0021542f, 0.0032012f, 0.0047573f, 0.0070697f, 0.010506f, 0.015613f, 0.023202f, 0.03448f, 0.05124f, 0.076146f, 0.11316f, 0.16816f, 0.2499f, 0.37138f, 0.55189f, 0.82015f, 1.2188f, 1.8112f, 2.6917f, 4f };
        static readonly float[] ToneY = { 0.00f, 0.00f, 0.00f, 0.00f, 0.32f, 1.15f, 2.40f, 4.37f, 7.51f, 12.47f, 18.88f, 26.93f, 37.07f, 49.79f, 65.53f, 84.52f, 106.54f, 130.69f, 155.33f, 178.49f, 198.49f, 214.52f, 226.64f, 235.47f, 241.76f, 246.20f };

        static double Display(double x)
        {
            if (x <= ToneX[0]) return 0;
            if (x >= ToneX[ToneX.Length - 1]) return ToneY[ToneY.Length - 1];
            for (int i = 1; i < ToneX.Length; i++)
                if (x <= ToneX[i])
                {
                    double t = (Math.Log(x) - Math.Log(ToneX[i - 1])) / (Math.Log(ToneX[i]) - Math.Log(ToneX[i - 1]));
                    return ToneY[i - 1] + t * (ToneY[i] - ToneY[i - 1]);
                }
            return ToneY[ToneY.Length - 1];
        }

        /// <summary>the scene-linear gray value H3VR's grading shows at this display level (-1 below the curve's toe)</summary>
        static double Linear(double level)
        {
            if (level <= ToneY[4]) return -1;
            for (int i = 5; i < ToneY.Length; i++)
                if (level <= ToneY[i])
                {
                    double t = (level - ToneY[i - 1]) / (ToneY[i] - ToneY[i - 1]);
                    return Math.Exp(Math.Log(ToneX[i - 1]) + t * (Math.Log(ToneX[i]) - Math.Log(ToneX[i - 1])));
                }
            return ToneX[ToneX.Length - 1];
        }

        static float Luma(Color c) => 0.2126f * c.r + 0.7152f * c.g + 0.0722f * c.b;

        /// <summary>URP's irradiance from a spot or point light at a surface point (RealtimeLights.hlsl: inverse square with
        /// the lightmapper's range window, linear-in-cosine cone falloff squared), linear color</summary>
        static Color LampIrradiance(Light l, Vector3 p, Vector3 n)
        {
            if (l == null || !l.isActiveAndEnabled) return Color.black;
            var L = l.transform.position - p;
            float d2 = Mathf.Max(L.sqrMagnitude, 1e-4f);
            L /= Mathf.Sqrt(d2);
            float factor = d2 / Mathf.Max(1e-4f, l.range * l.range);
            float smooth = Mathf.Clamp01(1f - factor * factor);
            float dist = smooth * smooth / d2;
            float ang = 1f;
            if (l.type == LightType.Spot)
            {
                float cosO = Mathf.Cos(Mathf.Deg2Rad * l.spotAngle * 0.5f), cosI = Mathf.Cos(Mathf.Deg2Rad * l.innerSpotAngle * 0.5f);
                float a = Mathf.Clamp01((Vector3.Dot(l.transform.forward, -L) - cosO) / Mathf.Max(1e-4f, cosI - cosO));
                ang = a * a;
            }
            float ndl = Mathf.Max(0f, Vector3.Dot(n, L));
            Color c = GraphicsSettings.lightsUseLinearIntensity ? l.color.linear * l.intensity : (l.color * l.intensity).linear;
            return c * (dist * ang * ndl);
        }

        static string Prop(object o, string name)
        {
            if (o == null) return "?";
            const BindingFlags F = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            try
            {
                for (var t = o.GetType(); t != null; t = t.BaseType)
                {
                    var p = t.GetProperty(name, F);
                    if (p != null) return p.GetValue(o)?.ToString() ?? "null";
                    var f = t.GetField(name, F);
                    if (f != null) return f.GetValue(o)?.ToString() ?? "null";
                }
            }
            catch (Exception e) { return "(" + e.GetType().Name + ")"; }
            return "n/a";
        }

        // the picture camera's own cull and URP's light data after it drew (begin/endCameraRendering of that camera)
        bool diagWanted;
        string diagCull = "not captured", diagAfter = "not captured";

        void DiagBegin(ScriptableRenderContext ctx, Camera cam)
        {
            if (!diagWanted || cam == null || cam.name != "F45 autotest camera") return;
            try
            {
                if (!cam.TryGetCullingParameters(false, out var p)) { diagCull = "no culling parameters"; return; }
                var cr = ctx.Cull(ref p);
                var vl = cr.visibleLights;
                var sb = new System.Text.StringBuilder($"{vl.Length} visible light(s) in the camera's own cull (maximum {p.maximumVisibleLights}):");
                for (int i = 0; i < vl.Length; i++)
                {
                    var v = vl[i];
                    sb.Append($" [{i}] {(v.light != null ? v.light.name : "?")} {v.lightType}, final color {v.finalColor}, range {v.range:F2}, screen rect {v.screenRect}");
                }
                diagCull = sb.ToString();
            }
            catch (Exception e) { diagCull = "cull failed: " + e.Message; }
        }

        void DiagEnd(ScriptableRenderContext ctx, Camera cam)
        {
            if (!diagWanted || cam == null || cam.name != "F45 autotest camera") return;
            diagWanted = false;
            try
            {
                string Kw(string k) { try { return $"{k} {(Shader.IsKeywordEnabled(k) ? "on" : "off")}"; } catch (Exception) { return k + " ?"; } }
                string Vec(string k) { try { return $"{k} {Shader.GetGlobalVector(k)}"; } catch (Exception) { return k + " ?"; } }
                string Arr(string k) { try { var a = Shader.GetGlobalVectorArray(k); return a == null || a.Length == 0 ? $"{k} unset" : $"{k}[0] {a[0]}, [1] {(a.Length > 1 ? a[1].ToString() : "-")}"; } catch (Exception e) { return $"{k} ({e.GetType().Name})"; } }
                var data = cam.GetUniversalAdditionalCameraData();
                var r = data != null ? data.scriptableRenderer : null;
                diagAfter = $"keywords after the picture camera drew: {Kw("_CLUSTER_LIGHT_LOOP")}, {Kw("_FORWARD_PLUS")}, {Kw("_ADDITIONAL_LIGHTS")}, {Kw("_ADDITIONAL_LIGHTS_VERTEX")}, {Kw("_LIGHT_LAYERS")}, {Kw("_LIGHT_COOKIES")}, {Kw("_MAIN_LIGHT_SHADOWS")}; " +
                            $"{Vec("_FPParams0")} (x, y: z-bin scale and offset; z: local lights; w: directional), {Vec("_FPParams1")}, {Vec("_FPParams2")}, {Vec("_AdditionalLightsCount")}, {Vec("_MainLightPosition")}, {Vec("_MainLightColor")}; " +
                            $"{Arr("_AdditionalLightsPosition")}; {Arr("_AdditionalLightsColor")}; {Arr("_AdditionalLightsAttenuation")}; {Arr("_AdditionalLightsSpotDir")}; " +
                            $"renderer {(r != null ? r.GetType().FullName : "none")} (rendering mode requested {Prop(r, "renderingModeRequested")}, actual {Prop(r, "renderingModeActual")}, cluster light loop {Prop(r, "usesClusterLightLoop")}), " +
                            $"camera renderer index {Prop(data, "m_RendererIndex")}, far {cam.farClipPlane}, near {cam.nearClipPlane}";
            }
            catch (Exception e) { diagAfter = "reading failed: " + e.Message; }
        }

        static string PipelineFacts()
        {
            var a = UniversalRenderPipeline.asset;
            return $"pipeline asset {(a != null ? a.name : "none")} (quality level {QualitySettings.names[QualitySettings.GetQualityLevel()]}, its own {(QualitySettings.renderPipeline != null ? QualitySettings.renderPipeline.name : "none")}, default {(GraphicsSettings.defaultRenderPipeline != null ? GraphicsSettings.defaultRenderPipeline.name : "none")}): " +
                   $"additional lights {Prop(a, "additionalLightsRenderingMode")}, per object {Prop(a, "maxAdditionalLightsCount")}, light cookies {Prop(a, "supportsLightCookies")}, rendering layers {Prop(a, "useRenderingLayers")}, " +
                   $"HDR {Prop(a, "supportsHDR")}, MSAA {Prop(a, "msaaSampleCount")}; lights use linear intensity {GraphicsSettings.lightsUseLinearIntensity}, color temperature {GraphicsSettings.lightsUseColorTemperature}";
        }

        static string LightFacts(Light l)
        {
            if (l == null) return "no lamp";
            var bo = l.bakingOutput;
            string ad;
            try { var d = l.GetUniversalAdditionalLightData(); ad = d != null ? $"URP light data rendering layers {(uint)d.renderingLayers}" : "no URP light data"; } catch (Exception e) { ad = "URP light data: " + e.Message; }
            return $"{l.name}: {l.type}, render mode {l.renderMode}, baking output (baked {bo.isBaked}, {bo.lightmapBakeType}, {bo.mixedLightingMode}), culling mask 0x{l.cullingMask:X8}, " +
                   $"rendering layer mask {l.renderingLayerMask}, object layer {l.gameObject.layer}, {ad}, shadows {l.shadows}, active {l.isActiveAndEnabled}";
        }

        IEnumerator NightChecks(LevelBuilder b)
        {
            var sp = b.SpawnPos;
            var lamp = b.VendoLamp;
            Plugin.Scene.environment.TryGetValue("night", out var env);
            bool moonless = Plugin.CfgNightMoon.Value <= 0f;

            // ---- the ambient: H3VR's stored probe x1 (Lighting.NightAmbient 1), as Unity shades it
            if (env != null && env.ambient != null && env.ambient.probe != null)
            {
                var h3 = Env.FromArray(env.ambient.probe, 1f);
                LightProbes.GetInterpolatedProbe(sp + Vector3.up, null, out var atSpawn);
                float worst = 0f; var sbA = new System.Text.StringBuilder();
                foreach (var (dn, dir) in new[] { ("up", Vector3.up), ("down", Vector3.down), ("side", Vector3.right) })
                {
                    Color want = Env.Eval(h3, dir), got = Env.Eval(RenderSettings.ambientProbe, dir), probe = Env.Eval(atSpawn, dir);
                    for (int c = 0; c < 3; c++)
                    {
                        worst = Mathf.Max(worst, Mathf.Abs(got[c] - want[c]) / Mathf.Max(want[c], 1e-5f));
                        worst = Mathf.Max(worst, Mathf.Abs(probe[c] - want[c]) / Mathf.Max(want[c], 1e-5f));
                    }
                    sbA.Append($"{dn} {got.r:0.00000}/{got.g:0.00000}/{got.b:0.00000} (light probes at the spawn {probe.r:0.00000}/{probe.g:0.00000}/{probe.b:0.00000}; H3VR x1 {want.r:0.00000}/{want.g:0.00000}/{want.b:0.00000}); ");
                }
                Check("night ambient is H3VR's stored probe x1, as Unity shades it", worst < 0.03 && Mathf.Approximately(Plugin.CfgNightAmbient.Value, 1f),
                      sbA + $"worst {worst * 100:F1} % (pass under 3 %); Lighting.NightAmbient {Plugin.CfgNightAmbient.Value} (1 = H3VR); post-processing exposure {F45PostFx.Exposure:+0.00;-0.00} EV (the day's)");
            }
            else Check("night ambient is H3VR's stored probe x1, as Unity shades it", false, "no stored night probe in the cache");

            // ---- the lamp: H3VR's spot with H3VR's values. 3.8.14 (the user's choice): it hangs on the Vendo's center line,
            // 1.86 m up and 0.57 m in front, pointing down and a little forward (LevelBuilder.LampFromVendo, LampAimFromVendo),
            // no longer at H3VR's height and aim. 4.2: 0.57 m is where it always ended up (4.1's check expected 0.297 m, the
            // point before an older step pushed it forward to the Vendo's face plus 0.25 m: 273 mm, straight ahead)
            var src = b.LampSource;
            if (lamp == null || src == null) Check("the Vendo lamp: H3VR's night spot with H3VR's values", false, "no lamp in the night level");
            else
            {
                var c0 = Env.Col(src.color);
                var f0 = Env.V3(src.forward);
                var pv = b.PlacedVendo;
                var wantPos = pv != null ? pv.TransformPoint(LevelBuilder.LampFromVendo) : Vector3.positiveInfinity;
                var wantAim = pv != null ? pv.TransformDirection(LevelBuilder.LampAimFromVendo).normalized : Vector3.zero;
                float aim = pv != null ? Vector3.Angle(lamp.transform.forward, wantAim) : 180f;
                float off = pv != null ? Vector3.Distance(lamp.transform.position, wantPos) : float.PositiveInfinity;
                bool same = lamp.type == LightType.Spot && src.type == "spot" && Mathf.Abs(lamp.intensity - src.intensity) < 1e-4f && Mathf.Abs(lamp.range - src.range) < 1e-3f &&
                            Mathf.Abs(lamp.spotAngle - src.spotAngle) < 0.01f && Mathf.Abs(lamp.color.r - c0.r) + Mathf.Abs(lamp.color.g - c0.g) + Mathf.Abs(lamp.color.b - c0.b) < 0.003f && aim < 0.5f && off < 0.005f;
                var v = b.Vendo != null ? b.Vendo.transform : null;
                string where = v != null ? $"{Vector3.Dot(lamp.transform.position - v.position, v.forward):F2} m in front of the Vendo's origin, {lamp.transform.position.y - v.position.y:F2} m above it" : "no Vendo";
                Check("the Vendo lamp: H3VR's night spot with H3VR's values, hung in front of the Vendo (3.8.14)", same,
                      $"H3VR: {src.name} {src.type}, intensity {src.intensity}, range {src.range}, angle {src.spotAngle}, color {c0}, aim {f0}, height {Env.V3(src.pos).y:F2}; " +
                      $"here: {lamp.type}, intensity {lamp.intensity}, range {lamp.range}, angle {lamp.spotAngle} (inner {lamp.innerSpotAngle}: URP's cone edge, H3VR used a cookie), color {lamp.color}, aim {lamp.transform.forward} ({aim:F1} deg off the Vendo's lamp aim), " +
                      $"at {lamp.transform.position} ({where}, {off * 1000f:F1} mm off the Vendo's lamp point); shadows: none yet (H3VR's: soft, High)");
            }
            Log("night: " + PipelineFacts());
            Log("night: lamp " + LightFacts(lamp));
            // the Vendo's own look at night (H3VR's spawner panel was unlit UI, drawn at full brightness)
            if (b.Vendo != null)
            {
                var rs = b.Vendo.GetComponentsInChildren<Renderer>(false);
                var mats = rs.Where(r => r != null && r.enabled).SelectMany(r => r.sharedMaterials.Where(m => m != null).Select(m => (r, m))).Take(24)
                             .Select(x => $"{x.r.name}: {x.m.name} ({x.m.shader?.name}{(x.m.IsKeywordEnabled("_EMISSION") ? ", emission " + (x.m.HasProperty("_EmissionColor") ? x.m.GetColor("_EmissionColor").ToString() : "?") : "")})");
                int canvases = b.Vendo.GetComponentsInChildren<Canvas>(false).Length;
                Log($"night: the Vendo's renderers (first 24 materials): {string.Join("; ", mats)}; {canvases} UI canvas(es)");
            }
            if (lamp == null) yield break;

            // ---- where the lamp's pool is: open level ground in front of it, the brightest by URP's formula (with H3VR's
            // height and aim, about 1.5-2.5 m in front of the lamp, 2.6-3.3 m from it), nothing standing on it
            var lp = lamp.transform.position; var lf = lamp.transform.forward;
            var fh = new Vector3(lf.x, 0f, lf.z); fh = fh.sqrMagnitude > 1e-4f ? fh.normalized : Vector3.right;
            var side = Vector3.Cross(Vector3.up, fh);
            var cands = new List<(Vector3 g, Vector3 n, float d, float e)>();
            for (float along = 0.25f; along <= 4.5f; along += 0.25f)
                for (float lat = -2f; lat <= 2f; lat += 0.25f)
                {
                    var g = lp + fh * along + side * lat;
                    if (!Physics.Raycast(new Vector3(g.x, lp.y + 1f, g.z), Vector3.down, out var hit, 10f, ~0, QueryTriggerInteraction.Ignore) || !b.IsLevelCollider(hit.collider)) continue;
                    var p = hit.point + hit.normal * 0.01f;
                    float e = Luma(LampIrradiance(lamp, p, hit.normal));
                    if (e <= 0f) continue;
                    cands.Add((p, hit.normal, Vector3.Distance(p, lp), e));
                }
            var camFrom = lp + fh * 0.3f + side * 1.4f + Vector3.up * 0.5f;
            bool Visible(Vector3 p) => !Physics.Linecast(camFrom, p + (camFrom - p).normalized * 0.05f, ~0, QueryTriggerInteraction.Ignore);
            var pool = new List<(Vector3 g, Vector3 n, float d, float e)>();
            foreach (var c in cands.Where(c => Visible(c.g)).OrderByDescending(c => c.e))
                if (pool.Count < 6 && pool.All(x => (x.g - c.g).sqrMagnitude > 0.16f)) pool.Add(c);
            // the test cubes stand where they hide no read point (10 degrees apart from each, as the camera sees them)
            bool Clear(Vector3 c) => pool.All(x => Vector3.Angle(c + Vector3.up * 0.2f - camFrom, x.g - camFrom) > 10f && (x.g - c).sqrMagnitude > 0.5f);
            var cubeSpots = new List<Vector3>();
            foreach (var c in cands.Where(c => Visible(c.g + Vector3.up * 0.4f)).OrderByDescending(c => c.e))
                if (cubeSpots.Count < 3 && Clear(c.g) && cubeSpots.All(x => (x - c.g).sqrMagnitude > 0.5f)) cubeSpots.Add(c.g);
            Log($"night: lamp pool: {cands.Count} lit ground point(s) by URP's formula, {pool.Count} read ({string.Join(", ", pool.Select(x => $"{x.g} at {x.d:F2} m, {x.e:0.0000}"))}), {cubeSpots.Count} test-cube spot(s)");
            if (pool.Count == 0) { Check("night: the ground under the lamp as H3VR predicts (within 6/255)", false, "no open, visible ground the lamp reaches"); yield break; }
            var poolC = Vector3.zero; foreach (var x in pool) poolC += x.g; poolC /= pool.Count;

            // ---- the test cubes: the level's material, a game item's material, URP's Lit; and the game item itself
            var made = new List<GameObject>();
            var cubeNames = new List<string>();
            GameObject item = null;
            try
            {
                var mats = new List<(string, Material)> { ("level material", b.OpaqueMaterial()) };
                var def = Footlong.Content.ContentLoadManager.GetAssetsOfType<Footlong.Content.ItemDef>().FirstOrDefault(d => d != null && d.name == "LootItem_Plate_Small");
                if (def != null && cubeSpots.Count > 0)
                {
                    bool done = false;
                    SpawnInto(def, poolC + Vector3.up * 0.05f + side * 0.0f, g => { item = g; done = true; });
                    float t0 = Time.realtimeSinceStartup;
                    while (!done && Time.realtimeSinceStartup - t0 < 10f) yield return null;
                }
                Material itemMat = null;
                if (item != null)
                {
                    foreach (var rb in item.GetComponentsInChildren<Rigidbody>()) rb.isKinematic = true;
                    var mr = item.GetComponentInChildren<MeshRenderer>();
                    itemMat = mr != null ? mr.sharedMaterial : null;
                    // the item lies flat at the far edge of the pool (it must not cover a read point)
                    var far = pool.OrderByDescending(x => (x.g - lp).sqrMagnitude).First().g + fh * 0.5f;
                    if (b.GroundBelow(far, out var fy)) far.y = fy + 0.02f;
                    item.transform.SetPositionAndRotation(far, Quaternion.identity);
                    Log($"night: the game's item {item.name} in the pool at {far}: material {(itemMat != null ? $"{itemMat.name} ({itemMat.shader?.name}, keywords [{string.Join(" ", itemMat.shaderKeywords)}])" : "none")}");
                }
                if (itemMat != null) mats.Add(("game item's material", itemMat));
                var lit = Shader.Find("Universal Render Pipeline/Lit");
                if (lit != null) mats.Add(("URP Lit", new Material(lit) { name = "F45 autotest URP Lit", color = new Color(0.5f, 0.5f, 0.5f) }));
                for (int i = 0; i < mats.Count && i < cubeSpots.Count; i++)
                {
                    if (mats[i].Item2 == null) continue;
                    var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
                    cube.name = "F45 autotest lamp cube " + i;
                    Destroy(cube.GetComponent<Collider>());
                    cube.layer = 3;
                    cube.transform.localScale = Vector3.one * 0.4f;
                    cube.transform.position = cubeSpots[i] + Vector3.up * 0.2f;
                    cube.GetComponent<MeshRenderer>().sharedMaterial = mats[i].Item2;
                    made.Add(cube); cubeNames.Add(mats[i].Item1 + $" ({mats[i].Item2.name}, {mats[i].Item2.shader?.name})");
                }
                var footlong = Materials.FootlongStandard();
                Log($"night: Footlong Standard declares _CLUSTER_LIGHT_LOOP: {(footlong != null ? footlong.keywordSpace.keywordNames.Contains("_CLUSTER_LIGHT_LOOP").ToString() : "shader not found")}; " +
                    $"the level material's keywords [{string.Join(" ", b.OpaqueMaterial()?.shaderKeywords ?? new string[0])}]");

                // ---- the albedo under the read points, from a picture with a known flat ambient (the lamp off)
                var probes = LightmapSettings.lightProbes;
                var savedProbes = probes != null ? probes.bakedProbes : null;
                var savedAmb = RenderSettings.ambientProbe;
                double[] albedo = new double[pool.Count];
                const float K = 0.3f;
                var flat = new SphericalHarmonicsL2(); flat.Clear(); flat.AddAmbientLight(new Color(K, K, K));
                float kEval = Luma(Env.Eval(flat, Vector3.up));
                bool lampWas = lamp.enabled;
                try
                {
                    lamp.enabled = false;
                    RenderSettings.ambientProbe = flat;
                    if (probes != null && savedProbes != null) { var arr = new SphericalHarmonicsL2[savedProbes.Length]; for (int i = 0; i < arr.Length; i++) arr[i] = flat; probes.bakedProbes = arr; }
                    readings = new List<(string, List<Vector3>)>();
                    for (int i = 0; i < pool.Count; i++) readings.Add(($"pool {i + 1}", new List<Vector3> { pool[i].g }));
                    yield return StartCoroutine(Picture(b, "lamp_pool_calibration", camFrom, poolC, 70f));
                    readings = null;
                    for (int i = 0; i < pool.Count; i++) { lastReadings.TryGetValue($"pool {i + 1}", out var lv); var x = Linear(lv); albedo[i] = x > 0 ? x / kEval : -1; }
                }
                finally
                {
                    RenderSettings.ambientProbe = savedAmb;
                    if (probes != null && savedProbes != null) probes.bakedProbes = savedProbes;
                    lamp.enabled = lampWas;
                    readings = null;
                }
                yield return null; yield return null;

                // ---- the pool with the lamp on (the diagnosis captured from this picture) and off
                var readCubes = new List<(string, List<Vector3>)>();
                for (int i = 0; i < made.Count; i++) readCubes.Add(($"cube {i + 1}", new List<Vector3> { made[i].transform.position + Vector3.up * 0.2f }));
                if (item != null) readCubes.Add(("game item", new List<Vector3> { item.transform.position + Vector3.up * 0.01f }));
                void SetReadings() { readings = new List<(string, List<Vector3>)>(); for (int i = 0; i < pool.Count; i++) readings.Add(($"pool {i + 1}", new List<Vector3> { pool[i].g })); readings.AddRange(readCubes); }
                double[] ReadPool() { var r = new double[pool.Count]; for (int i = 0; i < pool.Count; i++) { lastReadings.TryGetValue($"pool {i + 1}", out r[i]); } return r; }
                double[] ReadCubes() { var r = new double[readCubes.Count]; for (int i = 0; i < readCubes.Count; i++) { lastReadings.TryGetValue(readCubes[i].Item1, out r[i]); } return r; }
                RenderPipelineManager.beginCameraRendering += DiagBegin;
                RenderPipelineManager.endCameraRendering += DiagEnd;
                double[] on, off, cOn, cOff;
                try
                {
                    diagWanted = true; diagCull = diagAfter = "not captured";
                    SetReadings();
                    yield return StartCoroutine(Picture(b, "lamp_pool_on", camFrom, poolC, 70f));
                    readings = null;
                    on = ReadPool(); cOn = ReadCubes();
                    diagWanted = false;
                    lamp.enabled = false;
                    SetReadings();
                    try { yield return StartCoroutine(Picture(b, "lamp_pool_off", camFrom, poolC, 70f)); }
                    finally { lamp.enabled = lampWas; readings = null; }
                    off = ReadPool(); cOff = ReadCubes();
                }
                finally
                {
                    RenderPipelineManager.beginCameraRendering -= DiagBegin;
                    RenderPipelineManager.endCameraRendering -= DiagEnd;
                    diagWanted = false;
                }
                Log("night: lamp diagnosis, the picture camera's cull: " + diagCull);
                Log("night: lamp diagnosis, URP's state after that camera drew: " + diagAfter);

                // the prediction for each read point: URP's light at that point, H3VR's ambient, the calibrated albedo,
                // through H3VR's grading
                float ambUp = Luma(Env.Eval(RenderSettings.ambientProbe, Vector3.up));
                var sbP = new System.Text.StringBuilder();
                double sumOn = 0, sumOff = 0, sumPred = 0; int nOk = 0;
                for (int i = 0; i < pool.Count; i++)
                {
                    float e = Luma(LampIrradiance(lamp, pool[i].g, pool[i].n));
                    double pred = albedo[i] > 0 ? Display(albedo[i] * (e + ambUp)) : -1;
                    sbP.Append($"point {i + 1} at {pool[i].d:F2} m: lamp {e:0.0000}, albedo {albedo[i]:0.000}, predicted {pred:F1}, on {on[i]:F1}, off {off[i]:F1}; ");
                    if (on[i] >= 0 && off[i] >= 0 && pred >= 0) { sumOn += on[i]; sumOff += off[i]; sumPred += pred; nOk++; }
                }
                double mOn = nOk > 0 ? sumOn / nOk : -1, mOff = nOk > 0 ? sumOff / nOk : -1, mPred = nOk > 0 ? sumPred / nOk : -1;
                bool lights = nOk > 0 && mOn >= 3.0 * Math.Max(mOff, 1.0);
                var cubeTxt = new System.Text.StringBuilder();
                bool anyCube = false;
                for (int i = 0; i < readCubes.Count; i++)
                {
                    string nm = i < cubeNames.Count ? cubeNames[i] : "the game's item itself";
                    bool lit1 = cOn[i] >= 0 && cOff[i] >= 0 && cOn[i] >= 1.5 * Math.Max(cOff[i], 1.0);
                    anyCube |= lit1;
                    cubeTxt.Append($"{nm}: on {cOn[i]:F1}, off {cOff[i]:F1} ({(lit1 ? "lit" : "not lit")}); ");
                }
                Log("night: lamp pool readings: " + sbP + "test objects in the pool: " + cubeTxt);
                Check("the Vendo lamp lights the ground near the Vendo (with / without, picture pair)", lights,
                      $"{nOk} ground point(s) in the brightest part of the pool (in front of the Vendo): mean {mOn:F1}/255 with it, {mOff:F1}/255 without (pass: at least 3 x the unlit, and that at least 1); test objects: {cubeTxt}");
                Check("night: the ground under the lamp as H3VR predicts (within 6/255)", lights && moonless && Math.Abs(mOn - mPred) <= 6.0,
                      $"measured {mOn:F1}/255, predicted {mPred:F1}/255 from URP's light formula, the night ambient up {ambUp:0.00000}, each point's albedo (calibrated with a flat ambient of {kEval:0.000}), and H3VR's grading" +
                      (moonless ? "" : $" (not comparable: Lighting.NightMoon {Plugin.CfgNightMoon.Value} adds a moon)"));

                // ---- when URP's spot lights nothing: the same pool with one setting changed at a time
                if (!lights && !anyCube)
                {
                    var attempts = new List<(string what, Action set, Action undo)>();
                    var rm = lamp.renderMode; var ty = lamp.type; var it = lamp.intensity; var lay = lamp.gameObject.layer;
                    attempts.Add(($"render mode {(rm == LightRenderMode.ForcePixel ? "Auto" : "ForcePixel")}", () => lamp.renderMode = rm == LightRenderMode.ForcePixel ? LightRenderMode.Auto : LightRenderMode.ForcePixel, () => lamp.renderMode = rm));
                    attempts.Add(("a point light of the same range", () => lamp.type = LightType.Point, () => lamp.type = ty));
                    attempts.Add(("20 x the intensity", () => lamp.intensity = it * 20f, () => lamp.intensity = it));
                    attempts.Add(("the light object on the level's layer (3)", () => lamp.gameObject.layer = 3, () => lamp.gameObject.layer = lay));
                    attempts.Add(("the picture camera's far clip at 1000 m (the game's own scenes)", () => pictureFar = 1000f, () => pictureFar = 0f));
                    var sbT = new System.Text.StringBuilder();
                    for (int k = 0; k < attempts.Count; k++)
                    {
                        var (what, set, undo) = attempts[k];
                        set();
                        try
                        {
                            yield return null;
                            SetReadings();
                            yield return StartCoroutine(Picture(b, $"lamp_attempt{k + 1}", camFrom, poolC, 70f));
                        }
                        finally { undo(); readings = null; }
                        var r = ReadPool(); double m = r.Where(x => x >= 0).DefaultIfEmpty(-1).Average();
                        sbT.Append($"{what}: pool {m:F1}/255 ({(m >= 3.0 * Math.Max(mOff, 1.0) ? "LIGHTS" : "dark")}); ");
                    }
                    Log("night: URP's spot lights nothing as built; one change at a time: " + sbT);
                }
            }
            finally
            {
                foreach (var g in made) if (g != null) { var mr = g.GetComponent<MeshRenderer>(); if (mr != null && mr.sharedMaterial != null && mr.sharedMaterial.name == "F45 autotest URP Lit") Destroy(mr.sharedMaterial); Destroy(g); }
                if (item != null) Destroy(item);
                pictureFar = 0f;
            }

            // ---- unlit ground near the spawn (outside the lamp's reach): H3VR's dark
            var toSpawn = new Vector3(sp.x - lp.x, 0f, sp.z - lp.z);
            toSpawn = toSpawn.sqrMagnitude > 1e-4f ? toSpawn.normalized : -fh;
            var dark = new List<Vector3>();
            var eye = sp + Vector3.up * 1.7f;
            for (float r = 5f; r <= 9f && dark.Count < 6; r += 1f)
                for (float a = -50f; a <= 50f && dark.Count < 6; a += 25f)
                {
                    var g = sp + Quaternion.AngleAxis(a, Vector3.up) * toSpawn * r;
                    if (!Physics.Raycast(new Vector3(g.x, sp.y + 5f, g.z), Vector3.down, out var hit, 15f, ~0, QueryTriggerInteraction.Ignore) || !b.IsLevelCollider(hit.collider)) continue;
                    var p = hit.point + hit.normal * 0.01f;
                    if (Vector3.Distance(p, lp) < lamp.range + 0.5f) continue;
                    if (Physics.Linecast(eye, p + (eye - p).normalized * 0.05f, ~0, QueryTriggerInteraction.Ignore)) continue;
                    dark.Add(p);
                }
            if (dark.Count == 0) Check("night: unlit ground near the spawn as dark as H3VR's (at most 3/255)", false, "no open ground 5-9 m from the spawn outside the lamp's reach");
            else
            {
                var dc = Vector3.zero; foreach (var p in dark) dc += p; dc /= dark.Count;
                readings = new List<(string, List<Vector3>)> { ("unlit ground", dark) };
                yield return StartCoroutine(Picture(b, "night_unlit_ground", eye, dc, 75f));
                readings = null;
                lastReadings.TryGetValue("unlit ground", out var ug);
                Check("night: unlit ground near the spawn as dark as H3VR's (at most 3/255)", ug >= 0 && ug <= 3.0,
                      $"{dark.Count} ground point(s) 5-9 m from the spawn, beyond the lamp's {lamp.range} m: {ug:F1}/255 (H3VR's own night: 0-1; 3.2 with x3 ambient, the moon, and -0.43 EV read 6-10)");
            }
        }

        // after the return to the Hub: the lamp went with the level (no light of the mod anywhere)
        void LampGoneCheck()
        {
            var left = FindObjectsByType<Light>(FindObjectsInactive.Include, FindObjectsSortMode.None).Where(l => l != null && l.name.StartsWith("F45 ", StringComparison.Ordinal)).Select(l => l.name).ToList();
            Check("the Vendo lamp (and every light of the mod) gone in the Hub", left.Count == 0, left.Count == 0 ? "none left" : "still there: " + string.Join(", ", left));
        }
    }
}
