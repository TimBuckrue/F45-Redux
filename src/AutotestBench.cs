// 3.8: the benchmark stage of the self-test (notes\DESIGN.md 3.8, "Benchmark").
//   -f45-bench                    with -f45-autotest day|night: load the level, run only the benchmark (no checks), and
//                                 (with -f45-autotest-return) go back to the Hub as usual
//   -f45-bench-also               run the benchmark after the full self-test instead
//   -f45-bench-eye <W>x<H>        per-eye resolution (default 2016x2240: SteamVR's 100 % for a Valve Index, the game's
//                                 Render Scale "Quest (1.0x)" = the headset's own recommended size)
//   -f45-bench-fov <degrees>      vertical field of view per eye (default 104)
//   -f45-bench-seconds <s>        measured seconds per spot and setting (default 3; 0.75 s of warm-up before)
//   -f45-bench-configs <a,b,...>  only these settings (names below; default all)
//   -f45-bench-spots <a,b,...>    only these spots (default all)
//   -f45-bench-pictures 0|1       a left-eye picture per spot and setting, for exact before/after comparison (default 1)
// What a headset renders: two eye cameras 64 mm apart, each drawing the whole frame into an off-screen target of its own
// (the game runs OpenXR multi-pass, so each eye is a full URP camera render; MSAA 2, the game's default "Quest (2x
// MSAA)"; HDR as the head camera), the head camera and any other on-screen camera switched off, VSync off and no frame
// cap (vSyncCount 0, targetFrameRate -1). Output beside the pictures: F45_<variant>_bench.csv (one row per setting and
// spot), F45_<variant>_bench.json (load, memory, and the level's idle census), and bench\ pictures.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.Profiling;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace F45Redux
{
    public partial class Autotest
    {
        static bool _bench, _benchAlso;
        static SimulationMode? benchPhysicsMode;
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        internal static void ReadBenchArgs()
        {
            var a = Environment.GetCommandLineArgs();
            _bench = Array.IndexOf(a, "-f45-bench") >= 0;
            _benchAlso = Array.IndexOf(a, "-f45-bench-also") >= 0;
        }

        sealed class BenchConfig
        {
            internal string name, shadow, texture, post; internal bool ao, foliageOff, skipCasters, unsortedCasters, skipResolve, physics; internal float eyeScale = 1f;
            internal BenchConfig Clone(string n) => (BenchConfig)MemberwiseClone() is BenchConfig c ? WithName(c, n) : null;
            static BenchConfig WithName(BenchConfig c, string n) { c.name = n; return c; }
            internal BenchConfig(string n, string s, bool a, string p, string t, bool fo = false) { name = n; shadow = s; ao = a; post = p; texture = t; foliageOff = fo; }
        }

        sealed class BenchSpot
        {
            internal string name; internal Vector3 from, to; internal bool pan; internal float panYaw0, panYaw1, panSeconds;
        }

        // one row of the table
        sealed class BenchRow
        {
            internal string config, spot;
            internal int frames;
            internal double wallAvg, wallP50, wallP95, wallP99, cpu = -1, cpuMain = -1, cpuRender = -1, gpu = -1, spreadPct, gcBytesPerFrame;
            internal int gcCollections;
            internal readonly Dictionary<string, double> rec = new Dictionary<string, double>();
            internal int visRenderers; internal long visTris; internal int[] lodHist = new int[4];
            internal int[] casters = new int[4]; internal long[] casterTris = new long[4];
            internal string picture = "";
        }

        // the profiler counters and markers asked for; each is reported only where this player supplies it (Valid)
        static readonly (ProfilerCategory cat, string name, string col)[] RecorderList =
        {
            (ProfilerCategory.Internal, "Main Thread", "rec_main_thread_ms"),
            (ProfilerCategory.Render, "Batches Count", "batches"),
            (ProfilerCategory.Render, "SetPass Calls Count", "setpass"),
            (ProfilerCategory.Render, "Draw Calls Count", "draw_calls"),
            (ProfilerCategory.Render, "Triangles Count", "triangles"),
            (ProfilerCategory.Render, "Vertices Count", "vertices"),
            (ProfilerCategory.Render, "Shadow Casters Count", "shadow_casters"),
            (ProfilerCategory.Render, "Render Textures Count", "render_textures"),
            (ProfilerCategory.Render, "Used Buffers Bytes", "used_buffers_bytes"),
            (ProfilerCategory.Memory, "GC Allocated In Frame", "gc_alloc_in_frame"),
            (ProfilerCategory.Memory, "GC Allocation In Frame Count", "gc_alloc_count"),
            (ProfilerCategory.Memory, "Total Used Memory", "total_used_mem"),
            (ProfilerCategory.Memory, "Texture Memory", "texture_mem"),
            (ProfilerCategory.Memory, "Mesh Memory", "mesh_mem"),
            (ProfilerCategory.Physics, "Physics.Processing", "rec_physics_ms"),
            (ProfilerCategory.Physics, "Physics.Simulate", "rec_physics_sim_ms"),
            (ProfilerCategory.Scripts, "BehaviourUpdate", "rec_scripts_update_ms"),
            (ProfilerCategory.Scripts, "FixedBehaviourUpdate", "rec_scripts_fixed_ms"),
            (ProfilerCategory.Render, "F45 sun shadow map", "rec_f45_shadowmap_ms"),
            (ProfilerCategory.Render, "F45 foliage normals", "rec_f45_foliagenormals_ms"),
            (ProfilerCategory.Render, "F45 shadow and AO resolve", "rec_f45_resolve_ms"),
            (ProfilerCategory.Render, "F45 ambient occlusion", "rec_f45_ao_ms"),
        };

        // the mod's own passes (RenderGraph ProfilingSamplers): CPU and GPU time where recording works in this player
        static readonly (string col, Func<ProfilingSampler> s)[] SamplerList =
        {
            ("f45_shadowmap", () => F45Pass.samplerMap), ("f45_foliagenormals", () => F45Pass.samplerNormals),
            ("f45_resolve", () => F45Pass.samplerResolve), ("f45_ao", () => F45Pass.samplerAo),
        };

        static string BArg(string name, string def) => Arg(name) ?? def;

        IEnumerator Benchmark(LevelBuilder b, double levelUpSeconds)
        {
            var sp = b.SpawnPos;
            bool night = b.Variant == "night";
            int eyeW = 2016, eyeH = 2240;
            var eyeArg = BArg("-f45-bench-eye", "");
            if (eyeArg.Contains("x"))
            {
                var parts = eyeArg.Split('x');
                if (parts.Length == 2 && int.TryParse(parts[0], out var w) && int.TryParse(parts[1], out var h) && w >= 64 && h >= 64) { eyeW = w; eyeH = h; }
            }
            float fov = float.TryParse(BArg("-f45-bench-fov", "104"), NumberStyles.Float, Inv, out var fv) ? fv : 104f;
            float seconds = float.TryParse(BArg("-f45-bench-seconds", "3"), NumberStyles.Float, Inv, out var sv) ? Mathf.Max(0.5f, sv) : 3f;
            bool pictures = BArg("-f45-bench-pictures", "1") != "0";
            var onlyConfigs = BArg("-f45-bench-configs", "").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
            var onlySpots = BArg("-f45-bench-spots", "").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
            string picDir = Path.Combine(_out, "bench");
            if (pictures) Directory.CreateDirectory(picDir);

            // ---- settings: one at a time from H3VR's defaults (High shadows, AO off, H3VR grading, Full Res textures).
            // 4.1: the tex_* rows set RETUBED's Texture Quality group (the mod has no texture setting of its own); they are
            // left out when the group cannot be driven here (no group, or the player's RETUBED setting is not Full Res)
            string s0 = F45Graphics.CfgShadow.Value, p0 = F45Graphics.CfgPost.Value; bool a0 = F45Graphics.CfgAo.Value;
            string texWhy = TextureGroupDrivable(b);
            var configs = new List<BenchConfig>
            {
                new BenchConfig("base", "High", false, "H3VR", "Full Res"),
                new BenchConfig("shadow_off", F45Graphics.ShadowOffName, false, "H3VR", "Full Res"),
                new BenchConfig("shadow_medium", "Medium", false, "H3VR", "Full Res"),
                new BenchConfig("shadow_ultra", "Ultra", false, "H3VR", "Full Res"),
                new BenchConfig("foliage_normals_off", "High", false, "H3VR", "Full Res", true),
                new BenchConfig("ao_on", "High", true, "H3VR", "Full Res"),
                new BenchConfig("post_h3vr2", "High", false, "H3VR2", "Full Res"),
                new BenchConfig("tex_half", "High", false, "H3VR", "Half Res"),
                new BenchConfig("tex_quarter", "High", false, "H3VR", "Quarter Res"),
                new BenchConfig("tex_eighth", "High", false, "H3VR", "Eighth Res"),
                // 3.8 round 1: the shadows' cost split (the map's caster draws skipped: the picture is not valid), the
                // casters in 3.7's unsorted order (the before of round 1), and the eye size at a quarter and at twice the
                // pixels (what scales with pixels is GPU fill; what does not is per-draw CPU work)
                new BenchConfig("shadow_map_skipped", "High", false, "H3VR", "Full Res") { skipCasters = true },
                new BenchConfig("casters_unsorted", "High", false, "H3VR", "Full Res") { unsortedCasters = true },
                // 3.8.2: the resolve alone (base minus this), and the props' physics running (the benchmark otherwise holds
                // the physics still, so that the pictures of one run show every object in the same place)
                new BenchConfig("resolve_skipped", "High", false, "H3VR", "Full Res") { skipResolve = true },

                new BenchConfig("physics_running", "High", false, "H3VR", "Full Res") { physics = true },
                new BenchConfig("eye_quarter_px", "High", false, "H3VR", "Full Res") { eyeScale = 0.5f },
                new BenchConfig("eye_double_px", "High", false, "H3VR", "Full Res") { eyeScale = 1.41421356f },
                new BenchConfig("base_again", "High", false, "H3VR", "Full Res"),
            };
            if (onlyConfigs.Length > 0) configs = configs.Where(c => onlyConfigs.Contains(c.name) || c.name == "base" || c.name == "base_again").ToList();
            if (texWhy != null)
            {
                var gone = configs.Where(c => c.texture != "Full Res").Select(c => c.name).ToList();
                configs = configs.Where(c => c.texture == "Full Res").ToList();
                if (gone.Count > 0) Log($"bench: {string.Join(", ", gone)} left out: RETUBED's Texture Quality cannot be driven here ({texWhy})");
            }
            // 3.8.2: -f45-bench-quarter repeats the settings that split the mod's passes at a quarter of the pixels (half the
            // width and height), so the table shows which costs scale with pixels (GPU fill) and which do not
            if (Array.IndexOf(Environment.GetCommandLineArgs(), "-f45-bench-quarter") >= 0)
            {
                var q = new List<BenchConfig>();
                foreach (var c in configs)
                    if (c.eyeScale == 1f && new[] { "base", "shadow_off", "shadow_map_skipped", "resolve_skipped", "foliage_normals_off", "ao_on", "post_h3vr2" }.Contains(c.name))
                    { var k = c.Clone(c.name + "@q"); k.eyeScale = 0.5f; q.Add(k); }
                configs.InsertRange(configs.Count - 1, q);
            }

            // ---- spots: the worst views a player has
            var spots = new List<BenchSpot>
            {
                new BenchSpot { name = "spawn_downrange", from = sp + new Vector3(0, 1.7f, 0), to = sp + new Vector3(0, 1.2f, 25f) },
                new BenchSpot { name = "range_far", from = sp + new Vector3(0, 1.7f, 0), to = sp + new Vector3(0, 6f, 300f) },
                DensestTrees(b, sp),
                new BenchSpot { name = "ground_close", from = sp + new Vector3(0.4f, 0.45f, 0.8f), to = sp + new Vector3(0.2f, 0.05f, 4f) },
                new BenchSpot { name = "tables_behind", from = sp + new Vector3(0.9f, 1.6f, 0.4f), to = sp + new Vector3(0, 0.7f, -1.9f) },
                new BenchSpot { name = "behind", from = sp + new Vector3(0, 1.7f, 0), to = sp + new Vector3(0, 1.5f, -25f) },
                new BenchSpot { name = "foliage_near", from = sp + new Vector3(4f, 1.5f, 1f), to = sp + new Vector3(-4f, 1.0f, 6f) },
                new BenchSpot { name = "pan", from = sp + new Vector3(0, 1.7f, 0), pan = true, panYaw0 = -100f, panYaw1 = 100f, panSeconds = Mathf.Max(6f, 2f * seconds) },
            };
            if (onlySpots.Length > 0) spots = spots.Where(x => onlySpots.Contains(x.name)).ToList();

            // ---- frame pacing: no VSync, no cap
            int vs0 = QualitySettings.vSyncCount, fr0 = Application.targetFrameRate;
            // ---- 3.8.2: the props' physics held still for the whole run (but physics_running), so every picture of the run
            // shows each object where the others do: 3.8.1's pictures differed where shells rolled on the tables
            var physicsMode0 = benchPhysicsMode ?? Physics.simulationMode;
            Physics.simulationMode = SimulationMode.Script;
            var dynMasks = new Dictionary<string, bool>();
            var visibleByRoot = new List<string>();
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = -1;

            // ---- the eye rig; every other camera that draws to the screen is switched off for the run
            var head = b.HeadCamera;
            var switchedOff = new List<Camera>();
            foreach (var c in Camera.allCameras)
                if (c != null && c.enabled && c.targetTexture == null) { c.enabled = false; switchedOff.Add(c); }
            var rig = new GameObject("F45 bench rig");
            var eyes = new Camera[2]; var rts = new RenderTexture[2];
            for (int e = 0; e < 2; e++)
            {
                rts[e] = new RenderTexture(eyeW, eyeH, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB) { name = "F45 bench eye " + (e == 0 ? "L" : "R"), antiAliasing = 2 };
                rts[e].Create();
                var go = new GameObject(e == 0 ? "F45 bench eye L" : "F45 bench eye R");
                go.transform.SetParent(rig.transform, false);
                go.transform.localPosition = new Vector3(e == 0 ? -0.032f : 0.032f, 0f, 0f);
                var cam = go.AddComponent<Camera>();
                cam.stereoTargetEye = StereoTargetEyeMask.None;
                cam.targetTexture = rts[e];
                cam.clearFlags = CameraClearFlags.Skybox;
                cam.cullingMask = head != null ? head.cullingMask : ~0;
                cam.nearClipPlane = head != null ? head.nearClipPlane : 0.05f;
                cam.farClipPlane = Plugin.CfgDrawDistance.Value;
                cam.fieldOfView = fov;
                cam.allowHDR = head == null || head.allowHDR;
                cam.allowMSAA = true;
                cam.depth = 50 + e;
                var data = go.AddComponent<UniversalAdditionalCameraData>();
                var hd = head != null ? head.GetComponent<UniversalAdditionalCameraData>() : null;
                data.renderPostProcessing = hd == null || hd.renderPostProcessing;
                if (hd != null) { data.volumeLayerMask = hd.volumeLayerMask; data.antialiasing = hd.antialiasing; }
                eyes[e] = cam;
            }

            // ---- measuring tools, and which of them this player supplies
            bool ftm = FrameTimingManager.IsFeatureEnabled();
            var recs = new List<(string col, ProfilerRecorder r)>();
            foreach (var (cat, name, col) in RecorderList)
            {
                ProfilerRecorder r;
                try { r = ProfilerRecorder.StartNew(cat, name, 1); } catch (Exception) { continue; }
                recs.Add((col, r));
            }
            foreach (var (col, f) in SamplerList) { var s = f(); if (s != null) s.enableRecording = true; }
            var census = new StringBuilder();
            var rows = new List<BenchRow>();
            try
            {
                // ---- the level's idle census (no player action since the load)
                yield return new WaitForSecondsRealtime(1f);
                string censusJson = Census(b, levelUpSeconds, eyeW, eyeH, fov, seconds, ftm, recs, census);
                Log("benchmark: " + census.ToString().Replace("\n", "; "));
                var validRecs = recs.Where(x => x.r.Valid).Select(x => x.col).ToList();
                Log($"benchmark: eyes {eyeW}x{eyeH} each, vertical FOV {fov:F0}, MSAA 2, HDR {eyes[0].allowHDR}, post {eyes[0].GetComponent<UniversalAdditionalCameraData>().renderPostProcessing}; " +
                    $"{seconds:F1} s per spot after 0.75 s of warm-up; FrameTimingManager {(ftm ? "on" : "off (no CPU/GPU split: the wall time stands for both)")}; " +
                    $"profiler counters this player supplies: {(validRecs.Count > 0 ? string.Join(", ", validRecs) : "none")}; screen cameras switched off: {string.Join(", ", switchedOff.Select(c => c.name))}");

                foreach (var cfg in configs)
                {
                    yield return StartCoroutine(SetGraphics(cfg.shadow, cfg.ao, cfg.post, 8));
                    if (texWhy == null) yield return StartCoroutine(SetTextureLevel(b, Math.Max(0, Array.IndexOf(TexLevelNames, cfg.texture))));
                    F45Pass.FoliageNormalsOff = cfg.foliageOff;
                    F45Pass.SkipCasterDraws = cfg.skipCasters;
                    F45Pass.SortCasters = !cfg.unsortedCasters;
                    F45Pass.SkipResolve = cfg.skipResolve;
                    Physics.simulationMode = cfg.physics ? physicsMode0 : SimulationMode.Script;
                    SetEyeSize(eyes, rts, Mathf.Max(64, Mathf.RoundToInt(eyeW * cfg.eyeScale)), Mathf.Max(64, Mathf.RoundToInt(eyeH * cfg.eyeScale)));
                    try
                    {
                        foreach (var spot in spots)
                        {
                            var row = new BenchRow { config = cfg.name, spot = spot.name };
                            if (!spot.pan) rig.transform.SetPositionAndRotation(spot.from, Quaternion.LookRotation(spot.to - spot.from, Vector3.up));
                            else rig.transform.SetPositionAndRotation(spot.from, Quaternion.Euler(0f, spot.panYaw0, 0f));
                            // 3.8.4: the render graph of one frame, as URP compiled it (passes, resources, native render passes),
                            // at the spawn for the settings that add or remove the mod's passes
                            if (spot.name == "spawn_downrange" && cfg.eyeScale == 1f && new[] { "base", "shadow_off", "post_h3vr2", "ao_on", "resolve_skipped", "foliage_normals_off" }.Contains(cfg.name))
                                yield return StartCoroutine(LogGraph(Path.Combine(_out, $"F45_{b.Variant}_bench_graph_{cfg.name}.txt")));
                            // warm-up: the shadow map refits, the texture uploads finish, the timings settle
                            float until = Time.realtimeSinceStartup + 0.75f;
                            while (Time.realtimeSinceStartup < until) yield return null;
                            if (!spot.pan) CountView(b, eyes[0], row);
                            if (!spot.pan && cfg.name == "base") visibleByRoot.Add($"{spot.name}: " + VisibleByRoot(eyes[0]));
                            var dts = new List<double>();
                            double cpu = 0, cpuM = 0, cpuR = 0, gpu = 0; int nT = 0, nG = 0;
                            var recSum = new Dictionary<string, double>(); var recN = new Dictionary<string, int>();
                            var samp = new Dictionary<string, (double cpu, double gpu, int n)>();
                            long gcPos = 0; long lastMem = GC.GetTotalMemory(false); int gc0 = GC.CollectionCount(0);
                            var ft = new FrameTiming[1];
                            float tStart = Time.realtimeSinceStartup, dur = spot.pan ? spot.panSeconds : seconds;
                            var thirds = new double[3]; var thirdN = new int[3];
                            while (Time.realtimeSinceStartup - tStart < dur)
                            {
                                if (spot.pan)
                                {
                                    float u = Mathf.Clamp01((Time.realtimeSinceStartup - tStart) / dur);
                                    rig.transform.rotation = Quaternion.Euler(4f, Mathf.Lerp(spot.panYaw0, spot.panYaw1, u), 0f);
                                }
                                yield return null;
                                double dt = Time.unscaledDeltaTime * 1000.0;
                                dts.Add(dt);
                                int third = Mathf.Min(2, (int)(3f * (Time.realtimeSinceStartup - tStart) / dur));
                                thirds[third] += dt; thirdN[third]++;
                                if (ftm)
                                {
                                    FrameTimingManager.CaptureFrameTimings();
                                    if (FrameTimingManager.GetLatestTimings(1, ft) >= 1)
                                    {
                                        if (ft[0].cpuFrameTime > 0) { cpu += ft[0].cpuFrameTime; cpuM += ft[0].cpuMainThreadFrameTime; cpuR += ft[0].cpuRenderThreadFrameTime; nT++; }
                                        if (ft[0].gpuFrameTime > 0) { gpu += ft[0].gpuFrameTime; nG++; }
                                    }
                                }
                                foreach (var (col, r) in recs)
                                {
                                    if (!r.Valid) continue;
                                    double v = r.LastValue;
                                    if (col.StartsWith("rec_")) v /= 1e6;      // markers: nanoseconds
                                    recSum[col] = (recSum.TryGetValue(col, out var q) ? q : 0) + v;
                                    recN[col] = (recN.TryGetValue(col, out var k) ? k : 0) + 1;
                                }
                                foreach (var (col, f) in SamplerList)
                                {
                                    var s = f();
                                    if (s == null) continue;
                                    var cur = samp.TryGetValue(col, out var z) ? z : (0, 0, 0);
                                    samp[col] = (cur.cpu + s.cpuElapsedTime, cur.gpu + s.gpuElapsedTime, cur.n + 1);
                                }
                                long mem = GC.GetTotalMemory(false);
                                if (mem > lastMem) gcPos += mem - lastMem;
                                lastMem = mem;
                            }
                            row.frames = dts.Count;
                            if (dts.Count > 0)
                            {
                                var sorted = dts.OrderBy(x => x).ToList();
                                row.wallAvg = dts.Average();
                                row.wallP50 = sorted[sorted.Count / 2];
                                row.wallP95 = sorted[Math.Min(sorted.Count - 1, (int)(0.95 * sorted.Count))];
                                row.wallP99 = sorted[Math.Min(sorted.Count - 1, (int)(0.99 * sorted.Count))];
                                var tm = Enumerable.Range(0, 3).Where(i => thirdN[i] > 0).Select(i => thirds[i] / thirdN[i]).ToList();
                                row.spreadPct = tm.Count > 1 && row.wallAvg > 0 ? (tm.Max() - tm.Min()) / row.wallAvg * 100.0 : 0;
                            }
                            if (nT > 0) { row.cpu = cpu / nT; row.cpuMain = cpuM / nT; row.cpuRender = cpuR / nT; }
                            if (nG > 0) row.gpu = gpu / nG;
                            foreach (var kv in recSum) row.rec[kv.Key] = kv.Value / Math.Max(1, recN[kv.Key]);
                            foreach (var kv in samp)
                                if (kv.Value.n > 0) { row.rec[kv.Key + "_cpu_ms"] = kv.Value.cpu / kv.Value.n; row.rec[kv.Key + "_gpu_ms"] = kv.Value.gpu / kv.Value.n; }
                            row.gcBytesPerFrame = row.frames > 0 ? (double)gcPos / row.frames : 0;
                            row.gcCollections = GC.CollectionCount(0) - gc0;
                            if (pictures && !spot.pan)
                            {
                                string file = $"F45_{b.Variant}_{cfg.name}_{spot.name}.png";
                                SaveEye(rts[0], Path.Combine(picDir, file));
                                row.picture = "bench/" + file;
                                // 3.8.2: once per spot, the mask of what can differ between runs: every pixel that changes when
                                // the objects that move or settle (anything with a rigidbody, and everything not built by the
                                // level: the Vendo, the items, the player) are hidden, with their shadows
                                if (cfg.name == "base" && !dynMasks.ContainsKey(spot.name))
                                {
                                    dynMasks[spot.name] = true;
                                    var hidden = HideDynamic(b); var canv = HideCanvases();
                                    try { for (int k = 0; k < 3; k++) yield return null; }
                                    finally { foreach (var r in hidden) if (r != null) r.forceRenderingOff = false; foreach (var c in canv) if (c != null) c.enabled = true; }
                                    string dfile = $"F45_{b.Variant}_dynmask_{spot.name}.png";
                                    SaveDynMask(rts[0], Path.Combine(picDir, file), Path.Combine(picDir, dfile));
                                    for (int k = 0; k < 2; k++) yield return null;
                                }
                            }
                            rows.Add(row);
                        }
                    }
                    finally { F45Pass.FoliageNormalsOff = false; F45Pass.SkipCasterDraws = false; F45Pass.SortCasters = true; F45Pass.SkipResolve = false; Physics.simulationMode = SimulationMode.Script; }
                    // a short line per setting in the log
                    var cr = rows.Where(r => r.config == cfg.name).ToList();
                    Log($"benchmark {cfg.name}: " + string.Join(", ", cr.Select(r => $"{r.spot} {r.wallAvg:F2} ms ({1000.0 / Math.Max(r.wallAvg, 1e-3):F0} fps{(r.gpu > 0 ? $", GPU {r.gpu:F2}" : "")}{(r.cpuMain > 0 ? $", main {r.cpuMain:F2}, render {r.cpuRender:F2}" : "")}, spread {r.spreadPct:F1} %)")));
                }

                // ---- 3.8.3: the proof stage. For each optimization switch and spot: a picture with it off, one with it on,
                // and one with it off again, a few frames apart. What differs between the two "off" pictures moves by itself
                // (the screens, the creature); the switch is exact at that spot when "on" equals "off" everywhere else
                if (pictures && BArg("-f45-bench-proof", "1") != "0")
                {
                    var proofs = new List<(string name, bool ao, Action<bool> set)>
                    {
                        ("casters_sorted", false, on => F45Pass.SortCasters = on),
                    };
                    var lines = new List<string> { "proof,variant,spot,moving_pct,differ_px,differ_over2_px,max_diff,off_vs_off_again_px,verdict" };
                    SetEyeSize(eyes, rts, eyeW, eyeH);
                    if (texWhy == null) yield return StartCoroutine(SetTextureLevel(b, 0));
                    foreach (var (pname, pao, set) in proofs)
                    {
                        yield return StartCoroutine(SetGraphics("High", pao, "H3VR", 8));
                        var verdicts = new List<string>();
                        // 3.8.4: two variants per spot. "static": only the level's own objects that do not animate are drawn
                        // (the items, the Vendo, the player, the screens and panels, and anything animated are hidden), so
                        // nothing can move between the pictures and the verdict needs no mask at all (zero tolerance).
                        // "full": everything drawn, with the off / off-again mask, as in 3.8.3
                        foreach (var variant in new[] { "static", "full" })
                        foreach (var spot in spots)
                        {
                            if (spot.pan) continue;
                            rig.transform.SetPositionAndRotation(spot.from, Quaternion.LookRotation(spot.to - spot.from, Vector3.up));
                            Color32[] A = null, B = null, A2 = null;
                            List<Renderer> hiddenR = null; List<Canvas> hiddenC = null;
                            try
                            {
                                if (variant == "static") { hiddenR = HideMoving(b); hiddenC = HideCanvases(); }
                                set(false); for (int k = 0; k < 5; k++) yield return null; A = ReadEye(rts[0]);
                                set(true); for (int k = 0; k < 5; k++) yield return null; B = ReadEye(rts[0]);
                                set(false); for (int k = 0; k < 5; k++) yield return null; A2 = ReadEye(rts[0]);
                            }
                            finally
                            {
                                set(false);
                                if (hiddenR != null) foreach (var r in hiddenR) if (r != null) r.forceRenderingOff = false;
                                if (hiddenC != null) foreach (var c in hiddenC) if (c != null) c.enabled = true;
                            }
                            int w = rts[0].width, h = rts[0].height;
                            var live = new bool[A.Length];
                            int staticMoved = 0;
                            for (int i = 0; i < A.Length; i++)
                                if (A[i].r != A2[i].r || A[i].g != A2[i].g || A[i].b != A2[i].b)
                                    staticMoved++;
                            for (int i = 0; variant == "full" && i < A.Length; i++)
                                if (A[i].r != A2[i].r || A[i].g != A2[i].g || A[i].b != A2[i].b)
                                {
                                    int y = i / w, x = i % w;
                                    for (int dy = -4; dy <= 4; dy++)
                                        for (int dx = -4; dx <= 4; dx++)
                                        {
                                            int yy = y + dy, xx = x + dx;
                                            if (yy >= 0 && yy < h && xx >= 0 && xx < w) live[yy * w + xx] = true;
                                        }
                                }
                            int nLive = 0, nDiff = 0, nDiff2 = 0, max = 0;
                            for (int i = 0; i < A.Length; i++)
                            {
                                if (live[i]) { nLive++; continue; }
                                int d = Math.Max(Math.Abs(A[i].r - B[i].r), Math.Max(Math.Abs(A[i].g - B[i].g), Math.Abs(A[i].b - B[i].b)));
                                if (d > 0) { nDiff++; if (d > 2) nDiff2++; if (d > max) max = d; }
                            }
                            string verdict = nDiff == 0 ? "identical" : "DIFFERS";
                            if (variant == "static" && staticMoved > 0) verdict += $" (static pictures not steady: off and off-again differ on {staticMoved} px)";
                            lines.Add($"{pname},{variant},{spot.name},{100.0 * nLive / A.Length:F4},{nDiff},{nDiff2},{max},{staticMoved},{verdict}");
                            verdicts.Add($"{variant} {spot.name} {verdict}{(nDiff > 0 ? $" ({nDiff} px, max {max}/255)" : "")}{(variant == "full" ? $" (moving {100.0 * nLive / A.Length:F2} %)" : "")}");
                            if (nDiff > 0)
                            {
                                WritePixels(A, w, h, Path.Combine(picDir, $"F45_{b.Variant}_proof_{pname}_{variant}_{spot.name}_off.png"));
                                WritePixels(B, w, h, Path.Combine(picDir, $"F45_{b.Variant}_proof_{pname}_{variant}_{spot.name}_on.png"));
                            }
                        }
                        Log($"benchmark proof {pname}: " + string.Join(", ", verdicts));
                    }
                    File.WriteAllLines(Path.Combine(_out, $"F45_{b.Variant}_bench_proof.csv"), lines);
                    F45Pass.SortCasters = true;   // the shipped order (the proof's "off" for this switch was the old order)
                }

                // ---- the table and the summary
                WriteBenchCsv(Path.Combine(_out, $"F45_{b.Variant}_bench.csv"), b.Variant, rows);
                File.WriteAllText(Path.Combine(_out, $"F45_{b.Variant}_bench.json"), censusJson);
                File.WriteAllLines(Path.Combine(_out, $"F45_{b.Variant}_bench_visible.txt"), visibleByRoot);
                BenchSummary(rows);
            }
            finally
            {
                foreach (var (col, r) in recs) r.Dispose();
                foreach (var (col, f) in SamplerList) { var s = f(); if (s != null) s.enableRecording = false; }
                UnityEngine.Object.Destroy(rig);
                foreach (var rt in rts) if (rt != null) { rt.Release(); UnityEngine.Object.Destroy(rt); }
                foreach (var c in switchedOff) if (c != null) c.enabled = true;
                QualitySettings.vSyncCount = vs0;
                Application.targetFrameRate = fr0;
                F45Graphics.CfgShadow.Value = s0; F45Graphics.CfgAo.Value = a0; F45Graphics.CfgPost.Value = p0;
                RestoreTextureGroup();
                Physics.simulationMode = physicsMode0;
                F45Pass.SkipResolve = false;
                F45Pass.SortCasters = true;
            }
        }

        /// <summary>3.8.2: switches off (forceRenderingOff) every renderer that can move or settle between runs; returns them</summary>
        static List<Renderer> HideDynamic(LevelBuilder b)
        {
            var list = new List<Renderer>();
            foreach (var r in FindObjectsByType<Renderer>(FindObjectsSortMode.None))
            {
                if (r == null || !r.enabled || r.forceRenderingOff || r is ParticleSystemRenderer) continue;
                // 3.8.3: physics is held from the load, so rigidbodies no longer count: only what animates by itself
                bool dyn = r is SkinnedMeshRenderer || r.GetComponentInParent<Animator>(true) != null || r.GetComponentInParent<Animation>(true) != null;
                if (!dyn) continue;
                r.forceRenderingOff = true; list.Add(r);
            }
            return list;
        }

        /// <summary>3.8.4: for the strict proof: every renderer that is not the level's own or that animates (items, the
        /// Vendo, the player, skinned or animated objects, particles) switched off; returns them</summary>
        static List<Renderer> HideMoving(LevelBuilder b)
        {
            var list = new List<Renderer>();
            foreach (var r in FindObjectsByType<Renderer>(FindObjectsSortMode.None))
            {
                if (r == null || !r.enabled || r.forceRenderingOff) continue;
                bool moving = r is ParticleSystemRenderer || r is SkinnedMeshRenderer || !r.transform.IsChildOf(b.transform)
                              || r.GetComponentInParent<Animator>(true) != null || r.GetComponentInParent<Animation>(true) != null;
                if (!moving) continue;
                r.forceRenderingOff = true; list.Add(r);
            }
            return list;
        }

        /// <summary>3.8.3: the world-space canvases (screens and panels: the Vendo, the clay thrower's panel), switched off for
        /// the dynamic mask; returns them</summary>
        static List<Canvas> HideCanvases()
        {
            var list = new List<Canvas>();
            foreach (var c in FindObjectsByType<Canvas>(FindObjectsSortMode.None))
                if (c != null && c.enabled && c.renderMode == RenderMode.WorldSpace) { c.enabled = false; list.Add(c); }
            return list;
        }

        /// <summary>the picture saved just before (full) against the eye's target now (dynamic objects hidden): white where
        /// they differ</summary>
        static void SaveDynMask(RenderTexture rt, string fullPath, string maskPath)
        {
            var prev = RenderTexture.active;
            var now = new Texture2D(rt.width, rt.height, TextureFormat.RGBA32, false);
            var full = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            try
            {
                RenderTexture.active = rt;
                now.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0, false);
                now.Apply(false);
                if (!full.LoadImage(File.ReadAllBytes(fullPath)) || full.width != rt.width || full.height != rt.height) return;
                var a = now.GetPixels32(); var f = full.GetPixels32();
                var m = new Color32[a.Length];
                for (int i = 0; i < a.Length; i++)
                {
                    bool d = a[i].r != f[i].r || a[i].g != f[i].g || a[i].b != f[i].b;
                    m[i] = d ? new Color32(255, 255, 255, 255) : new Color32(0, 0, 0, 255);
                }
                now.SetPixels32(m); now.Apply(false);
                File.WriteAllBytes(maskPath, now.EncodeToPNG());
            }
            finally { RenderTexture.active = prev; UnityEngine.Object.Destroy(now); UnityEngine.Object.Destroy(full); }
        }

        static void SetEyeSize(Camera[] eyes, RenderTexture[] rts, int w, int h)
        {
            for (int e = 0; e < 2; e++)
            {
                if (rts[e] != null && rts[e].width == w && rts[e].height == h) continue;
                var old = rts[e];
                rts[e] = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB) { name = old != null ? old.name : "F45 bench eye", antiAliasing = 2 };
                rts[e].Create();
                eyes[e].targetTexture = rts[e];
                if (old != null) { old.Release(); UnityEngine.Object.Destroy(old); }
            }
        }

        /// <summary>the direction from the spawn with the most foliage renderers within 200 m (a 30-degree cone, 24 directions)</summary>
        static BenchSpot DensestTrees(LevelBuilder b, Vector3 sp)
        {
            var eye = sp + new Vector3(0, 1.7f, 0);
            var pts = new List<Vector3>();
            foreach (var r in b.GetComponentsInChildren<Renderer>(false))
                if (r != null && (r.renderingLayerMask & F45Shading.FoliageLayerBit) != 0) pts.Add(r.bounds.center);
            int best = -1, bestN = -1;
            for (int k = 0; k < 24; k++)
            {
                var dir = Quaternion.Euler(0f, 15f * k, 0f) * Vector3.forward;
                int n = 0;
                foreach (var p in pts)
                {
                    var d = p - eye; d.y = 0;
                    float m = d.magnitude;
                    if (m < 2f || m > 200f) continue;
                    if (Vector3.Dot(d / m, dir) > 0.966f) n++;
                }
                if (n > bestN) { bestN = n; best = k; }
            }
            var bd = Quaternion.Euler(0f, 15f * Math.Max(0, best), 0f) * Vector3.forward;
            return new BenchSpot { name = "densest_trees", from = eye, to = eye + bd * 40f + Vector3.up * 2f };
        }

        static readonly Dictionary<Mesh, long> triCache = new Dictionary<Mesh, long>();

        static long Tris(Renderer r)
        {
            Mesh m = null;
            if (r is MeshRenderer) { var f = r.GetComponent<MeshFilter>(); m = f != null ? f.sharedMesh : null; }
            else if (r is SkinnedMeshRenderer sk) m = sk.sharedMesh;
            if (m == null) return 0;
            if (triCache.TryGetValue(m, out var t)) return t;
            long n = 0;
            for (int i = 0; i < m.subMeshCount; i++) n += m.GetIndexCount(i) / 3;
            triCache[m] = n;
            return n;
        }

        /// <summary>what the left eye has in view (a CPU estimate: frustum test on the renderers' bounds, each LOD group's
        /// active level computed as Unity does from its size, distance, the field of view, and QualitySettings.lodBias), and
        /// the casters inside each cascade's culling planes of this frame's shadow fit</summary>
        static void CountView(LevelBuilder b, Camera cam, BenchRow row)
        {
            var planes = GeometryUtility.CalculateFrustumPlanes(cam);
            var inactive = new HashSet<Renderer>();
            var lodOf = new Dictionary<Renderer, int>();
            float tanHalf = Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad), bias = QualitySettings.lodBias;
            foreach (var g in b.GetComponentsInChildren<LODGroup>(false))
            {
                var lods = g.GetLODs();
                var t = g.transform;
                float scale = Mathf.Max(Mathf.Abs(t.lossyScale.x), Mathf.Max(Mathf.Abs(t.lossyScale.y), Mathf.Abs(t.lossyScale.z)));
                float dist = Vector3.Distance(cam.transform.position, t.TransformPoint(g.localReferencePoint));
                float rel = g.size * scale / Mathf.Max(1e-3f, 2f * dist * tanHalf) * bias;
                int active = lods.Length;   // culled
                for (int i = 0; i < lods.Length; i++) if (rel >= lods[i].screenRelativeTransitionHeight) { active = i; break; }
                for (int i = 0; i < lods.Length; i++)
                    foreach (var r in lods[i].renderers)
                        if (r != null) { if (i != active) inactive.Add(r); else lodOf[r] = i; }
            }
            int casterMask = F45ShadowFit.CasterMask;
            foreach (var r in b.GetComponentsInChildren<Renderer>(false))
            {
                if (r == null || !r.enabled || r.forceRenderingOff || inactive.Contains(r) || r is ParticleSystemRenderer) continue;
                var bb = r.bounds;
                if ((cam.cullingMask & (1 << r.gameObject.layer)) != 0 && GeometryUtility.TestPlanesAABB(planes, bb))
                {
                    row.visRenderers++;
                    row.visTris += Tris(r);
                    if (lodOf.TryGetValue(r, out var li)) row.lodHist[Math.Min(3, li)]++;
                }
                if (F45ShadowFit.Valid && (casterMask & (1 << r.gameObject.layer)) != 0)
                    for (int c = 0; c < Math.Min(4, F45ShadowFit.Count); c++)
                        if (GeometryUtility.TestPlanesAABB(F45ShadowFit.CascadePlanes[c], bb)) { row.casters[c]++; row.casterTris[c] += Tris(r); }
            }
        }

        /// <summary>3.8.2: every enabled renderer in the scene inside the eye's frustum, counted by its top-level object (the
        /// level's, the game's, the items'), to explain draw-call differences between runs</summary>
        static string VisibleByRoot(Camera cam)
        {
            var planes = GeometryUtility.CalculateFrustumPlanes(cam);
            var by = new Dictionary<string, int>();
            foreach (var r in FindObjectsByType<Renderer>(FindObjectsSortMode.None))
            {
                if (r == null || !r.enabled || r.forceRenderingOff || !r.gameObject.activeInHierarchy) continue;
                if ((cam.cullingMask & (1 << r.gameObject.layer)) == 0 || !GeometryUtility.TestPlanesAABB(planes, r.bounds)) continue;
                var t = r.transform; while (t.parent != null && t.parent.parent != null) t = t.parent;
                string k = (t.parent != null ? t.parent.name + "/" : "") + t.name;
                by[k] = by.TryGetValue(k, out var n) ? n + 1 : 1;
            }
            // 3.8.3: world-space canvases draw through CanvasRenderers, which the loop above does not see
            foreach (var c in FindObjectsByType<Canvas>(FindObjectsSortMode.None))
            {
                if (c == null || !c.isActiveAndEnabled || c.renderMode != RenderMode.WorldSpace) continue;
                int n = 0;
                foreach (var cr in c.GetComponentsInChildren<CanvasRenderer>(false)) if (cr != null && !cr.cull && cr.gameObject.activeInHierarchy) n++;
                var t = c.transform; while (t.parent != null && t.parent.parent != null) t = t.parent;
                string k = "canvas " + (t.parent != null ? t.parent.name + "/" : "") + t.name;
                by[k] = by.TryGetValue(k, out var m) ? m + n : n;
            }
            return string.Join(", ", by.OrderByDescending(x => x.Value).Select(x => $"{x.Key} {x.Value}"));
        }

        /// <summary>3.8.4: turns on the RenderGraph's own frame logging (RenderGraph.debugParams: enableLogging,
        /// logFrameInformation, logResources; internal, reached by reflection) for two frames and writes what it logs</summary>
        IEnumerator LogGraph(string path)
        {
            var got = new List<string>();
            Application.LogCallback cb = (msg, st, type) => got.Add(msg);
            string how = SetGraphLogging(true);
            Application.logMessageReceived += cb;
            try { for (int k = 0; k < 3; k++) yield return null; }
            finally { Application.logMessageReceived -= cb; SetGraphLogging(false); }
            File.WriteAllText(path, how + "\n\n" + string.Join("\n", got));
        }

        static string SetGraphLogging(bool on)
        {
            const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
            try
            {
                object rg = null;
                foreach (var f in typeof(UniversalRenderPipeline).GetFields(Any))
                    if (typeof(UnityEngine.Rendering.RenderGraphModule.RenderGraph).IsAssignableFrom(f.FieldType))
                    { rg = f.IsStatic ? f.GetValue(null) : (RenderPipelineManager.currentPipeline is UniversalRenderPipeline p ? f.GetValue(p) : null); if (rg != null) break; }
                if (rg == null) return "no RenderGraph found on UniversalRenderPipeline";
                var dpf = rg.GetType().GetField("debugParams", Any);
                var dpp = dpf == null ? rg.GetType().GetProperty("debugParams", Any) : null;
                object dp = dpf != null ? dpf.GetValue(rg) : dpp?.GetValue(rg);
                if (dp == null) return "RenderGraph has no debugParams";
                var set = new List<string>();
                foreach (var n in new[] { "enableLogging", "logFrameInformation", "logResources" })
                {
                    var f = dp.GetType().GetField(n, Any);
                    if (f != null && f.FieldType == typeof(bool)) { f.SetValue(dp, on); set.Add(n); continue; }
                    var pr = dp.GetType().GetProperty(n, Any);
                    if (pr != null && pr.PropertyType == typeof(bool) && pr.CanWrite) { pr.SetValue(dp, on); set.Add(n); }
                }
                if (dp.GetType().IsValueType) { if (dpf != null) dpf.SetValue(rg, dp); else dpp?.SetValue(rg, dp); }
                return $"RenderGraph logging {(on ? "on" : "off")}: {string.Join(", ", set)}";
            }
            catch (Exception e) { return "RenderGraph logging not available: " + e.Message; }
        }

        /// <summary>3.8.4: the game's URP asset and renderer settings (every bool, number, and enum field), for the census</summary>
        static string UrpSettings()
        {
            const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
            var sb = new StringBuilder();
            void Dump(string tag, object o)
            {
                if (o == null) return;
                foreach (var f in o.GetType().GetFields(Any))
                {
                    var t = f.FieldType;
                    if (!(t.IsPrimitive || t.IsEnum)) continue;
                    object v; try { v = f.GetValue(o); } catch (Exception) { continue; }
                    sb.Append($"{tag}.{f.Name}={v}; ");
                }
            }
            var asset = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
            Dump("asset", asset);
            if (asset != null)
            {
                var rdl = typeof(UniversalRenderPipelineAsset).GetField("m_RendererDataList", Any)?.GetValue(asset) as ScriptableRendererData[];
                if (rdl != null) for (int i = 0; i < rdl.Length; i++) Dump("renderer" + i, rdl[i]);
            }
            return sb.ToString();
        }

        static Color32[] ReadEye(RenderTexture rt)
        {
            var prev = RenderTexture.active;
            var tex = new Texture2D(rt.width, rt.height, TextureFormat.RGBA32, false);
            try
            {
                RenderTexture.active = rt;
                tex.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0, false);
                tex.Apply(false);
                return tex.GetPixels32();
            }
            finally { RenderTexture.active = prev; UnityEngine.Object.Destroy(tex); }
        }

        static void WritePixels(Color32[] px, int w, int h, string path)
        {
            var tex = new Texture2D(w, h, TextureFormat.RGBA32, false);
            try { tex.SetPixels32(px); tex.Apply(false); File.WriteAllBytes(path, tex.EncodeToPNG()); }
            finally { UnityEngine.Object.Destroy(tex); }
        }

        static void SaveEye(RenderTexture rt, string path)
        {
            var prev = RenderTexture.active;
            var tex = new Texture2D(rt.width, rt.height, TextureFormat.RGBA32, false);
            try
            {
                RenderTexture.active = rt;
                tex.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0, false);
                tex.Apply(false);
                File.WriteAllBytes(path, tex.EncodeToPNG());
            }
            finally { RenderTexture.active = prev; UnityEngine.Object.Destroy(tex); }
        }

        /// <summary>load time, memory, and what ticks in the level while nothing happens; also returned as JSON</summary>
        string Census(LevelBuilder b, double levelUpSeconds, int eyeW, int eyeH, float fov, float seconds, bool ftm, List<(string col, ProfilerRecorder r)> recs, StringBuilder log)
        {
            var st = b.Stats;
            var j = new StringBuilder("{\n");
            void J(string k, string v, bool last = false) => j.Append($"  \"{k}\": {v}{(last ? "" : ",")}\n");
            string Q(string s) => "\"" + (s ?? "").Replace("\\", "/").Replace("\"", "'") + "\"";
            J("variant", Q(b.Variant)); J("plugin", Q(Plugin.Version)); J("unity", Q(Application.unityVersion));
            J("graphics", Q(SystemInfo.graphicsDeviceType + " " + SystemInfo.graphicsDeviceName)); J("cpu", Q(SystemInfo.processorType));
            J("eye", Q($"{eyeW}x{eyeH}")); J("fov", fov.ToString("F0", Inv)); J("seconds_per_spot", seconds.ToString("F1", Inv));
            J("frame_timing_manager", ftm ? "true" : "false");
            J("recorders_valid", "[" + string.Join(", ", recs.Where(x => x.r.Valid).Select(x => Q(x.col))) + "]");
            J("level_up_s", levelUpSeconds.ToString("F2", Inv)); J("build_s", st.BuildSeconds.ToString("F2", Inv));
            J("cache_read_s", st.CacheReadSeconds.ToString("F2", Inv)); J("navmesh_s", st.NavMeshSeconds.ToString("F2", Inv));
            J("cache_mb", (st.CacheBytes / 1048576).ToString(Inv));
            J("unity_allocated_mb", (Profiler.GetTotalAllocatedMemoryLong() / 1048576).ToString(Inv));
            J("unity_reserved_mb", (Profiler.GetTotalReservedMemoryLong() / 1048576).ToString(Inv));
            J("managed_mb", (GC.GetTotalMemory(false) / 1048576).ToString(Inv));
            J("texture_memory_current_mb", (Texture.currentTextureMemory / 1048576).ToString(Inv));
            J("texture_memory_total_mb", (Texture.totalTextureMemory / 1048576).ToString(Inv));
            J("level_texture_mb", (st.TextureBytes / 1048576).ToString(Inv));
            // the level's meshes (its own, not the game's)
            long meshBytes = 0; int meshes = 0; var seenM = new HashSet<Mesh>();
            foreach (var mf in b.GetComponentsInChildren<MeshFilter>(true))
            {
                var m = mf.sharedMesh;
                if (m == null || !seenM.Add(m)) continue;
                meshes++;
                for (int s = 0; s < m.vertexBufferCount; s++) meshBytes += (long)m.GetVertexBufferStride(s) * m.vertexCount;
                long idx = 0; for (int s = 0; s < m.subMeshCount; s++) idx += m.GetIndexCount(s);
                meshBytes += idx * (m.indexFormat == UnityEngine.Rendering.IndexFormat.UInt32 ? 4 : 2);
            }
            J("level_meshes", meshes.ToString(Inv)); J("level_mesh_mb", (meshBytes / 1048576.0).ToString("F1", Inv));
            // renderers, materials, LOD groups
            var rends = b.GetComponentsInChildren<Renderer>(true);
            var mats = new HashSet<Material>(); int multiMat = 0, casters = 0, foliage = 0;
            foreach (var r in rends)
            {
                var sm = r.sharedMaterials; if (sm.Length > 1) multiMat++;
                foreach (var m in sm) if (m != null) mats.Add(m);
                // the mod's casters: every renderer on its caster layers (it draws them by layer; Unity's own
                // shadowCastingMode is off on the level's renderers, as the game's URP draws no shadows)
                if ((F45ShadowFit.CasterMask & (1 << r.gameObject.layer)) != 0) casters++;
                if ((r.renderingLayerMask & F45Shading.FoliageLayerBit) != 0) foliage++;
            }
            int srpCompatible = mats.Count(m => m.shader != null && m.shader.name == Materials.ShaderName);
            J("level_renderers", rends.Length.ToString(Inv)); J("level_renderers_multi_material", multiMat.ToString(Inv));
            J("level_shadow_casters", casters.ToString(Inv)); J("level_foliage_renderers", foliage.ToString(Inv));
            J("level_materials", mats.Count.ToString(Inv)); J("level_materials_footlong", srpCompatible.ToString(Inv));
            J("level_materials_instancing", mats.Count(m => m.enableInstancing).ToString(Inv));
            J("level_lod_groups", b.GetComponentsInChildren<LODGroup>(true).Length.ToString(Inv));
            J("lod_bias", QualitySettings.lodBias.ToString("F2", Inv)); J("draw_distance_m", Plugin.CfgDrawDistance.Value.ToString("F0", Inv));
            // physics while idle (the whole scene: the level's and the game's)
            var bodies = FindObjectsByType<Rigidbody>(FindObjectsSortMode.None);
            int inLevel = 0, awake = 0, kinematic = 0, awakeLevel = 0;
            foreach (var rb in bodies)
            {
                bool lvl = rb.transform.IsChildOf(b.transform);
                if (lvl) inLevel++;
                if (rb.isKinematic) kinematic++;
                if (!rb.IsSleeping()) { awake++; if (lvl) awakeLevel++; }
            }
            J("rigidbodies", bodies.Length.ToString(Inv)); J("rigidbodies_level", inLevel.ToString(Inv));
            J("rigidbodies_awake_idle", awake.ToString(Inv)); J("rigidbodies_awake_idle_level", awakeLevel.ToString(Inv));
            J("rigidbodies_kinematic", kinematic.ToString(Inv));
            var colTypes = new Dictionary<string, int>();
            foreach (var c in FindObjectsByType<Collider>(FindObjectsSortMode.None))
            {
                if (!c.enabled) continue;
                string k = c is MeshCollider mc ? (mc.convex ? "MeshCollider convex" : "MeshCollider") : c.GetType().Name;
                if (c.isTrigger) k += " trigger";
                if (c.attachedRigidbody == null) k += " static"; else if (c.attachedRigidbody.isKinematic) k += " kinematic";
                k += c.transform.IsChildOf(b.transform) ? " (level)" : " (game)";
                colTypes[k] = colTypes.TryGetValue(k, out var n) ? n + 1 : 1;
            }
            J("colliders", "{" + string.Join(", ", colTypes.OrderByDescending(x => x.Value).Select(x => $"{Q(x.Key)}: {x.Value}")) + "}");
            J("fixed_dt_ms", (Time.fixedDeltaTime * 1000f).ToString("F2", Inv));
            // scripts that tick while idle: enabled behaviours whose type declares Update, LateUpdate, or FixedUpdate
            var ticking = new Dictionary<string, int>();
            var declares = new Dictionary<Type, bool>();
            foreach (var mb in FindObjectsByType<MonoBehaviour>(FindObjectsSortMode.None))
            {
                if (mb == null || !mb.isActiveAndEnabled) continue;
                var t = mb.GetType();
                if (!declares.TryGetValue(t, out var d))
                {
                    d = false;
                    for (var tt = t; tt != null && tt != typeof(MonoBehaviour); tt = tt.BaseType)
                        foreach (var nm in new[] { "Update", "LateUpdate", "FixedUpdate" })
                            if (tt.GetMethod(nm, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly) != null) d = true;
                    declares[t] = d;
                }
                if (!d) continue;
                string k = t.Name + (mb.transform.IsChildOf(b.transform) ? " (level)" : "");
                ticking[k] = ticking.TryGetValue(k, out var n) ? n + 1 : 1;
            }
            J("ticking_behaviours", ticking.Values.Sum().ToString(Inv));
            J("ticking_by_type", "{" + string.Join(", ", ticking.OrderByDescending(x => x.Value).Take(25).Select(x => $"{Q(x.Key)}: {x.Value}")) + "}");
            var ps = FindObjectsByType<ParticleSystem>(FindObjectsSortMode.None);
            J("particle_systems", ps.Length.ToString(Inv)); J("particle_systems_alive", ps.Count(p => p.IsAlive(false)).ToString(Inv));
            var aus = FindObjectsByType<AudioSource>(FindObjectsSortMode.None);
            J("audio_sources_enabled", aus.Count(a => a.isActiveAndEnabled).ToString(Inv)); J("audio_sources_playing", aus.Count(a => a.isPlaying).ToString(Inv));
            J("urp_settings", Q(UrpSettings()));
            J("lights", FindObjectsByType<Light>(FindObjectsSortMode.None).Count(l => l.isActiveAndEnabled).ToString(Inv), true);
            j.Append("}\n");
            log.Append($"load: level up {levelUpSeconds:F1} s (build {st.BuildSeconds:F1}, cache read {st.CacheReadSeconds:F1}, navmesh {st.NavMeshSeconds:F1}); " +
                       $"memory: Unity {Profiler.GetTotalAllocatedMemoryLong() / 1048576} MB allocated, textures {Texture.currentTextureMemory / 1048576} MB, level meshes {meshBytes / 1048576.0:F0} MB ({meshes}); " +
                       $"level: {rends.Length} renderers, {mats.Count} materials, {casters} shadow casters, {foliage} foliage; " +
                       $"idle: {bodies.Length} rigidbodies ({awake} awake), {colTypes.Values.Sum()} colliders, {ticking.Values.Sum()} ticking behaviours, {ps.Count(p => p.IsAlive(false))} particle systems alive, {aus.Count(a => a.isPlaying)} audio sources playing");
            return j.ToString();
        }

        static void WriteBenchCsv(string path, string variant, List<BenchRow> rows)
        {
            var recCols = rows.SelectMany(r => r.rec.Keys).Distinct().OrderBy(x => x).ToList();
            var sb = new StringBuilder();
            sb.Append("variant,config,spot,frames,fps,wall_ms,wall_p50_ms,wall_p95_ms,wall_p99_ms,spread_pct,cpu_ms,cpu_main_ms,cpu_render_ms,gpu_ms,gc_bytes_per_frame,gc_collections,visible_renderers,visible_tris,lod0,lod1,lod2,lod3plus,casters_c0,casters_c1,casters_c2,casters_c3,caster_tris_c0,caster_tris_c1,caster_tris_c2,caster_tris_c3");
            foreach (var c in recCols) sb.Append(',').Append(c);
            sb.Append(",picture\n");
            string F(double v, string fmt = "F3") => v < 0 ? "" : v.ToString(fmt, Inv);
            foreach (var r in rows)
            {
                sb.Append($"{variant},{r.config},{r.spot},{r.frames},{F(1000.0 / Math.Max(r.wallAvg, 1e-3), "F1")},{F(r.wallAvg)},{F(r.wallP50)},{F(r.wallP95)},{F(r.wallP99)},{F(r.spreadPct, "F2")},");
                sb.Append($"{F(r.cpu)},{F(r.cpuMain)},{F(r.cpuRender)},{F(r.gpu)},{F(r.gcBytesPerFrame, "F0")},{r.gcCollections},{r.visRenderers},{r.visTris},");
                sb.Append($"{r.lodHist[0]},{r.lodHist[1]},{r.lodHist[2]},{r.lodHist[3]},{r.casters[0]},{r.casters[1]},{r.casters[2]},{r.casters[3]},{r.casterTris[0]},{r.casterTris[1]},{r.casterTris[2]},{r.casterTris[3]}");
                foreach (var c in recCols) sb.Append(',').Append(r.rec.TryGetValue(c, out var v) ? v.ToString("G6", Inv) : "");
                sb.Append(',').Append(r.picture).Append('\n');
            }
            File.WriteAllText(path, sb.ToString());
        }

        void BenchSummary(List<BenchRow> rows)
        {
            double Avg(string cfg, Func<BenchRow, double> f) { var x = rows.Where(r => r.config == cfg).Select(f).Where(v => v > 0).ToList(); return x.Count > 0 ? x.Average() : -1; }
            var sb = new StringBuilder();
            foreach (var cfg in rows.Select(r => r.config).Distinct())
                sb.Append($"{cfg} wall {Avg(cfg, r => r.wallAvg):F2} ms, GPU {Avg(cfg, r => r.gpu):F2}, CPU main {Avg(cfg, r => r.cpuMain):F2}, render {Avg(cfg, r => r.cpuRender):F2}; ");
            Log("benchmark summary (mean over the spots): " + sb);
            // repeatability: the same setting at the start and the end of the run, spot by spot
            var a = rows.Where(r => r.config == "base").ToDictionary(r => r.spot);
            var z = rows.Where(r => r.config == "base_again").ToDictionary(r => r.spot);
            var rep = new List<string>(); double worst = 0;
            foreach (var kv in a)
                if (z.TryGetValue(kv.Key, out var e) && kv.Value.wallAvg > 0)
                {
                    double d = (e.wallAvg - kv.Value.wallAvg) / kv.Value.wallAvg * 100.0;
                    double g = kv.Value.gpu > 0 && e.gpu > 0 ? (e.gpu - kv.Value.gpu) / kv.Value.gpu * 100.0 : double.NaN;
                    worst = Math.Max(worst, Math.Abs(d));
                    rep.Add($"{kv.Key} wall {d:+0.0;-0.0} %{(double.IsNaN(g) ? "" : $", GPU {g:+0.0;-0.0} %")}");
                }
            Log($"benchmark repeatability (base at the end against the start): {string.Join("; ", rep)}; worst wall {worst:F1} %; within-spot spread (thirds of each window) median {rows.Select(r => r.spreadPct).OrderBy(x => x).ElementAtOrDefault(rows.Count / 2):F1} %");
            // the mod's own passes by difference (A/B against the base, per spot, GPU where measured, else wall)
            string Diff(string cfg, bool sign)
            {
                var parts = new List<string>();
                foreach (var kv in a)
                {
                    var o = rows.FirstOrDefault(r => r.config == cfg && r.spot == kv.Key);
                    if (o == null) continue;
                    bool useGpu = kv.Value.gpu > 0 && o.gpu > 0;
                    double d = useGpu ? kv.Value.gpu - o.gpu : kv.Value.wallAvg - o.wallAvg;
                    if (!sign) d = -d;
                    parts.Add($"{kv.Key} {d:+0.00;-0.00}{(useGpu ? "" : " (wall)")}");
                }
                return string.Join(", ", parts);
            }
            Log("benchmark: cost of the mod's own passes (ms; base minus the setting without it): shadows (map, foliage normals, resolve) " + Diff("shadow_off", true) +
                "; foliage normals " + Diff("foliage_normals_off", true) + "; AO (on minus off) " + Diff("ao_on", false) + "; H3VR grading (against H3VR2's) " + Diff("post_h3vr2", true));
            // a frame-rate cap shows as a floor at a round frame time with little spread
            var capped = rows.Where(r => r.frames > 20 && r.wallP50 > 0 && new[] { 1000.0 / 60, 1000.0 / 72, 1000.0 / 80, 1000.0 / 90, 1000.0 / 120, 1000.0 / 144, 1000.0 / 165, 1000.0 / 240 }.Any(c => Math.Abs(r.wallP50 - c) / c < 0.01) && (r.wallP95 - r.wallP50) / r.wallP50 < 0.02).ToList();
            Log(capped.Count > 0 ? $"benchmark: WARNING: {capped.Count} rows sit at a round frame time (a frame cap or VSync?): " + string.Join(", ", capped.Take(6).Select(r => $"{r.config}/{r.spot} {r.wallP50:F2} ms")) : "benchmark: no frame cap seen (no row sits at a round frame time)");
        }
    }
}
