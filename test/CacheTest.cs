// Offline test of the plugin's cache reading (no Unity, no game): the plugin's own CacheModel.cs (JSON model, read with
// the game's Newtonsoft.Json) and CacheFormat.cs (texture, cubemap, mesh parsing) run over a real cache.
//   dotnet CacheTest.dll <cache folder>
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using F45Redux;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

static class CacheTest
{
    static int pass, fail;

    static void Check(string what, bool ok, string detail)
    {
        if (ok) pass++; else fail++;
        Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {what}: {detail}");
    }

    static int Main(string[] args)
    {
        string dir = args.Length > 0 ? args[0] : Path.Combine("..", "cache");
        var man = JsonConvert.DeserializeObject<Manifest>(File.ReadAllText(Path.Combine(dir, "manifest.json")));
        Check("manifest", man != null && man.complete && man.format == 8, $"format {man?.format}, complete {man?.complete}, {man?.files?.Count} files, {man?.total_bytes / 1048576} MB");
        int missing = man.files.Count(kv => !CacheStore.IsRunTimeFile(kv.Key) && (!File.Exists(Path.Combine(dir, kv.Key)) || new FileInfo(Path.Combine(dir, kv.Key)).Length != kv.Value.size));
        Check("files present with the manifest's sizes", missing == 0, $"{missing} missing or resized (the plugin's own icons are not counted)");
        // 4.3: the start's own check (CacheStore.Check) judges this cache good, whatever icons the game left in it
        string why = CacheStore.Check(dir, man.format, "0.0.0", out _);
        Check("the plugin's start-up check judges the cache good", why == null, why ?? "good");
        string json = File.ReadAllText(Path.Combine(dir, "scene.json"));
        var scene = JsonConvert.DeserializeObject<SceneData>(json);
        if (scene != null)
        {
            int uv1 = scene.meshes.Count(m => (m.flags & CacheFormat.F_UV1) != 0);
            int det = scene.materials.Count(m => m.detail >= 0);
            int mix = scene.materials.Count(m => m.name.Contains("_mix") && m.template == "CUT_PBR_N" && m.@base >= 0 && m.@base < scene.textures.Count);
            int recalc = scene.meshes.Count(m => (m.flags & CacheFormat.F_RECALC_TAN) != 0);
            Check("layered ground (format 3)", mix > 0 && recalc > 0, $"{mix} alpha-tested blend overlays, {recalc} ground meshes with tangents computed in the game");
            Check("vault props and items", scene.props != null && scene.props.Count > 0 && scene.items != null && scene.items.Count > 0 &&
                  scene.props.All(p => scene.bodies.Any(b => b.path == p.path)),
                  $"{scene.props?.Count} props, {scene.items?.Count} items, {scene.bodies.Count(b => b.shardOf != null)} shard bodies");
            // format 4: H3VR's breakables, their effects and sounds, the bin, loaded magazines
            var bk = scene.breakables;
            var paths = new HashSet<string>(scene.bodies.Select(b => b.path));
            int bad = 0;
            if (bk != null)
            {
                foreach (var e in bk.shatter)
                {
                    if (!paths.Contains(e.body) || e.shards.Any(x => !paths.Contains(x)) || e.passthrough.Any(i => i < 0 || i >= bk.shatter.Count)) bad++;
                    if (e.spawn.Any(x => x.fx < 0 || x.fx >= bk.fx.Count || x.pose == null || x.pose.Length != 7) || e.pose == null || e.pose.Length != 7) bad++;
                    if (e.audio.clips.Any(c => c < 0 || c >= bk.sfx.Count) || e.integrity.Length != 2 || e.mults.Length != 4 || e.cutoffs.Length != 4) bad++;
                    if (e.core != null && !scene.renderers.Any(r => r.body_path == e.body && r.node != null && (r.node == e.core || r.node.StartsWith(e.core + "/")))) bad++;
                }
                foreach (var so in bk.soda) if (!paths.Contains(so.body) || so.explosion < 0 || so.nodes.Values.Any(n => !scene.renderers.Any(r => r.body_path == so.body && r.node == n))) bad++;
                foreach (var f in bk.fx) foreach (var sy in f.systems)
                    {
                        var r = sy.renderer;
                        if (r.mode == 4 ? (r.material < 0 || r.material >= scene.materials.Count || r.meshes == null || r.meshes.Length == 0 || r.meshes.Any(m => m < 0 || m >= scene.meshes.Count))
                                         : (r.texture >= scene.textures.Count)) bad++;
                    }
                foreach (var sf in bk.sfx) { var b = File.ReadAllBytes(Path.Combine(dir, sf.file)); if (b.Length < 44 || b[0] != (byte)'R' || b[1] != (byte)'I') bad++; }
                foreach (var bi in bk.bins) if (!paths.Contains(bi.body) || !bi.trigger) bad++;
                foreach (var st in bk.steel ?? new List<SteelInfo>()) if (!paths.Contains(st.body) || st.audio.clips.Length == 0 || bk.pools == null || !bk.pools.ContainsKey(st.pool)) bad++;
            }
            int loadedItems = scene.items.Count(i => i.rounds != null && i.rounds.Length > 0);
            Check("breakables (format 6)", bk != null && bk.shatter.Count > 0 && bk.soda.Count > 0 && bk.fx.Count > 0 && bk.sfx.Count > 0 && bk.bins.Count > 0 && bk.steel != null && bk.steel.Count > 0 && bk.blast != null && bk.blast.radius > 0 && bk.blast.curve.Length > 1 && bad == 0 && loadedItems > 0,
                  bk == null ? "none" : $"{bk.shatter.Count} shatterables, {bk.soda.Count} soda cans, {bk.fx.Count} effects ({bk.fx.Sum(f => f.systems.Count)} particle systems), {bk.sfx.Count} sounds, {bk.bins.Count} bin volumes, {bk.steel?.Count} steel targets, pools [{string.Join(", ", bk.pools != null ? bk.pools.Keys.ToArray() : new string[0])}], {loadedItems} loaded magazines/clips; {bad} bad references");
            // format 7: the clay thrower (H3VR's ThingFlinger) and its panel, as the plugin reads them
            var fl = bk?.flinger;
            if (fl != null)
            {
                int fbad = 0;
                var props = scene.props.Where(p => p.id == "ThingFlinger").ToList();
                foreach (var p in props) if (!paths.Contains(p.path) || p.flags == null || !p.flags.ContainsKey("m_launchElevationIndex")) fbad++;
                foreach (var n in fl.nodes)
                {
                    if (n.image != null && (n.image.sprite < 0 || n.image.sprite >= fl.sprites.Count)) fbad++;
                    if (n.text != null && (n.text.font < 0 || n.text.font >= fl.fonts.Count)) fbad++;
                    foreach (var c in n.button?.calls ?? new List<FlingerCall>())
                        if (!(c.target is string s && s == "flinger") && !(c.target is long l && l >= 0 && l < fl.nodes.Count && fl.nodes[(int)l].set != null)) fbad++;
                }
                foreach (var s in fl.sprites) if (s.texture < 0 || s.texture >= scene.textures.Count) fbad++;
                foreach (var f in fl.fonts) if (!File.Exists(Path.Combine(dir, f.file)) || new FileInfo(Path.Combine(dir, f.file)).Length != f.bytes) fbad++;
                string[] sets = { "LaunchElevation", "LaunchVelocity", "LaunchSpread", "AutoDelete", "ProgramLength", "WaveSize", "TimeBetweenWaves" };
                foreach (var k in sets)
                    if (!fl.values.TryGetValue(k, out var vals) || !fl.fields.TryGetValue("OBS_" + k, out var si) || fl.nodes[si].set == null || fl.nodes[si].set.buttons.Length != vals.Length) fbad++;
                int buttons = fl.nodes.Count(n => n.button != null);
                Check("clay thrower and its panel (format 7)", props.Count == 2 && fbad == 0 && buttons == 53 && fl.beeps.Count == 2 && fl.fire.clips.Length > 0 && fl.muzzle?.pose != null && fl.scan?.halfExtents != null,
                      $"{props.Count} throwers, {fl.nodes.Count} panel objects, {buttons} buttons, {fl.sprites.Count} sprites, {fl.fonts.Count} fonts ({string.Join(", ", fl.fonts.Select(f => f.name))}), values {string.Join("; ", sets.Select(k => k + " " + string.Join("/", fl.values.TryGetValue(k, out var v) ? v : new float[0])))}; {fbad} bad references");
            }
            else Check("clay thrower and its panel (format 7)", false, "no thrower data");
            // format 8: the trees' vertex colors (H3VR's wind mask), and H3VR's flashlights under lights/
            var wind = scene.meshes.Where(m => m.wind).ToList();
            int windBad = 0; int firs = 0; var lows = new List<float>(); var tops = new List<float>(); var mids = new List<float>(); var levels = new List<float>();
            byte[] wbin = File.ReadAllBytes(Path.Combine(dir, "meshes.bin"));
            foreach (var m in wind) if (CacheFormat.ColorOffset(m) < 0) windBad++;
            // the firs' most detailed meshes (the far cross cards and the poplar plants mask differently)
            var firMeshes = scene.renderers.Where(r => r.name != null && r.name.StartsWith("Fir_") && r.mesh >= 0 && (r.lod == null || r.lod.Length < 2 || r.lod[1] == 0))
                                           .Select(r => scene.meshes[r.mesh]).Where(m => m.wind).Distinct().ToList();
            foreach (var m in firMeshes)
            {
                int co = CacheFormat.ColorOffset(m);
                var a = CacheFormat.Decode(wbin, m);
                var order = Enumerable.Range(0, m.v).OrderBy(i => a.Pos[i * 3 + 1]).ToList();
                int n = Math.Max(1, m.v / 20);
                lows.Add((float)order.Take(n).Average(i => wbin[co + i * 4] / 255.0));
                tops.Add((float)order.Skip(m.v - n).Average(i => wbin[co + i * 4] / 255.0));
                // 2.11.1: graded, as H3VR has it (2.11.0 clamped every nonzero red to 1): the middle fifth by height
                mids.Add((float)order.Skip(2 * m.v / 5).Take(Math.Max(1, m.v / 5)).Average(i => wbin[co + i * 4] / 255.0));
                levels.Add(Enumerable.Range(0, m.v).Select(i => wbin[co + i * 4]).Distinct().Count());
                firs++;
            }
            Check("trees keep H3VR's wind mask (format 8)", wind.Count > 0 && windBad == 0 && firs > 0 && Median(lows) < 0.1f && Median(tops) > 0.9f && Median(mids) > 0.15f && Median(mids) < 0.85f && Median(levels) >= 16,
                  $"{wind.Count} meshes with colors kept, {windBad} without; red at the lowest 5 % {Median(lows):F2}, in the middle fifth {Median(mids):F2} (pass 0.15 to 0.85), at the top 5 % {Median(tops):F2} " +
                  $"(median of {firs} fir meshes; lowest 5 % from {(lows.Count > 0 ? lows.Min() : 0):F2} to {(lows.Count > 0 ? lows.Max() : 0):F2}); distinct red values per mesh {Median(levels):F0} (pass at least 16: 2.11.0 kept 2)");
            bool lights = File.Exists(Path.Combine(dir, "lights", "lights.json")) && File.Exists(Path.Combine(dir, "lights", "meshes.bin"));
            Check("H3VR's flashlights (format 8)", lights, lights ? "lights/lights.json and lights/meshes.bin present" : "lights/ missing");
        }
        var raw = JObject.Parse(json);
        Check("scene.json into the plugin's model", scene?.renderers != null && scene.materials != null && scene.meshes != null,
              $"{scene.renderers.Count} renderers, {scene.materials.Count} materials, {scene.meshes.Count} meshes, {scene.textures.Count} textures, {scene.colliders.Count} colliders, {scene.bodies.Count} bodies, {scene.lodgroups.Count} LOD groups");
        Check("both levels have a name and thumbnail", scene.levels.ContainsKey("day") && scene.levels.ContainsKey("night") &&
              scene.levels.Values.All(l => !string.IsNullOrEmpty(l.name) && File.Exists(Path.Combine(dir, l.thumbnail ?? "-"))),
              string.Join(", ", scene.levels.Select(kv => $"{kv.Key}: '{kv.Value.name}' {kv.Value.width}x{kv.Value.height}")));

        // textures, as Assets.Texture reads them
        int texBad = 0; long texBytes = 0;
        foreach (var t in scene.textures)
        {
            try
            {
                var h = CacheFormat.ReadTex(File.ReadAllBytes(Path.Combine(dir, t.file)));
                if (h.Width != t.width || h.Height != t.height || h.Mips != t.mips || h.Format != t.unity_format || h.Linear != t.linear) texBad++;
                texBytes += h.DataLength;
            }
            catch (Exception e) { texBad++; Console.WriteLine("  " + t.file + ": " + e.Message); }
        }
        Check("textures parse and match scene.json", texBad == 0, $"{scene.textures.Count} textures, {texBad} bad, {texBytes / 1048576} MB of data");

        // cubemaps
        int cubes = 0, cubeBad = 0;
        foreach (var kv in scene.environment)
            foreach (var f in new[] { kv.Value.skybox?.file, kv.Value.reflection?.file })
            {
                if (string.IsNullOrEmpty(f)) continue;
                cubes++;
                try { var h = CacheFormat.ReadCube(File.ReadAllBytes(Path.Combine(dir, f))); Console.WriteLine($"  {f}: {h.Size}x{h.Size} format {h.Format}, {h.Mips} mips"); }
                catch (Exception e) { cubeBad++; Console.WriteLine("  " + f + ": " + e.Message); }
            }
        Check("cubemaps (skies, reflections)", cubeBad == 0 && cubes >= 3, $"{cubes} cubemaps, {cubeBad} bad");

        // meshes, as Assets.Mesh decodes them
        var bin = File.ReadAllBytes(Path.Combine(dir, "meshes.bin"));
        int meshBad = 0; long verts = 0, tris = 0;
        foreach (var m in scene.meshes)
        {
            try
            {
                var a = CacheFormat.Decode(bin, m);
                int maxIdx = a.Idx.Length > 0 ? a.Idx.Max() : -1;
                bool inBounds = true;
                for (int i = 0; i < m.v && inBounds; i++)
                    for (int c = 0; c < 3; c++)
                        if (a.Pos[i * 3 + c] < m.bounds[c] - 1e-3f || a.Pos[i * 3 + c] > m.bounds[c + 3] + 1e-3f) { inBounds = false; break; }
                int subSum = m.sub.Sum(s => s[1]);
                bool nrmOk = a.Nrm == null || Enumerable.Range(0, m.v).All(i => Math.Abs(Math.Sqrt(a.Nrm[i * 3] * a.Nrm[i * 3] + a.Nrm[i * 3 + 1] * a.Nrm[i * 3 + 1] + a.Nrm[i * 3 + 2] * a.Nrm[i * 3 + 2]) - 1) < 0.05);
                if (maxIdx >= m.v || subSum != m.i || m.i % 3 != 0 || !inBounds || !nrmOk) { meshBad++; Console.WriteLine($"  mesh {m.id} {m.name}: maxIdx {maxIdx}/{m.v}, sub {subSum}/{m.i}, bounds {inBounds}, normals {nrmOk}"); }
                verts += m.v; tris += m.i / 3;
            }
            catch (Exception e) { meshBad++; Console.WriteLine($"  mesh {m.id}: {e.Message}"); }
        }
        Check("meshes decode (indices, bounds, unit normals)", meshBad == 0, $"{scene.meshes.Count} meshes, {verts:N0} vertices, {tris:N0} triangles, {meshBad} bad");

        // references and per-variant counts, as the builder uses them
        foreach (var (variant, bit) in new[] { ("day", 1), ("night", 2) })
        {
            var rs = scene.renderers.Where(r => (r.mask & bit) != 0).ToList();
            long lod0 = rs.Where(r => r.lod == null || r.lod[1] == 0).Sum(r => (long)r.tris);
            long want = (long)raw["stats"][variant]["triangles_lod0"];
            Check($"{variant}: renderers and triangles agree with the extractor", lod0 == want, $"{rs.Count} renderers, {lod0:N0} LOD0 triangles (extractor: {want:N0})");
            int badRef = rs.Count(r => (r.mesh >= scene.meshes.Count) || (r.mesh < 0 && string.IsNullOrEmpty(r.primitive)) || r.mats.Any(x => x >= scene.materials.Count));
            Check($"{variant}: renderer references", badRef == 0, $"{badRef} bad");
            var cs = scene.colliders.Where(c => (c.mask & bit) != 0).ToList();
            int noSurf = cs.Count(c => string.IsNullOrEmpty(c.surface));
            Check($"{variant}: colliders have a surface", noSurf == 0, $"{cs.Count} colliders: " + string.Join(", ", cs.GroupBy(c => c.surface).Select(g => $"{g.Key} {g.Count()}")));
            var env = scene.environment[variant];
            Check($"{variant}: environment", env.skybox != null && env.ambient != null && env.lights != null && env.lights.Count > 0,
                  $"sky {env.skybox?.source_shader} -> {env.skybox?.format} {env.skybox?.size}, fog {env.fog.on} {env.fog.density}, ambient mode {env.ambient.mode}, lights {string.Join(", ", env.lights.Select(l => l.type + " " + l.name))}");
        }
        var bodyPaths = new HashSet<string>(scene.bodies.Select(b => b.path));
        int jointsBad = scene.bodies.SelectMany(b => b.joints).Count(j => j.connected != null && !bodyPaths.Contains(j.connected));
        Check("steel target bodies and joints", scene.bodies.Count > 0 && jointsBad == 0, $"{scene.bodies.Count} bodies, {scene.bodies.Sum(b => b.joints.Count)} joints, {jointsBad} dangling");
        Check("spawn and kiosk points", scene.points.spawn?.pos != null && scene.points.kiosk?.pos != null && scene.points.kiosk.bounds != null,
              $"spawn {string.Join(",", scene.points.spawn.pos)} yaw {scene.points.spawn.yaw}; kiosk {string.Join(",", scene.points.kiosk.pos)} yaw {scene.points.kiosk.yaw}; {scene.points.targets.Count} targets");
        int lodBad = scene.lodgroups.Sum(g => g.lods.Sum(l => l.renderers.Count(r => r >= scene.renderers.Count)));
        Check("LOD groups", lodBad == 0 && scene.lodgroups.All(g => g.lods.Count > 0), $"{scene.lodgroups.Count} groups, {lodBad} bad references");
        Console.WriteLine($"cache test: {pass} passed, {fail} failed");
        return fail == 0 ? 0 : 1;
        static float Median(List<float> v) { if (v.Count == 0) return float.NaN; var o = v.OrderBy(x => x).ToList(); return o[o.Count / 2]; }
}
}
