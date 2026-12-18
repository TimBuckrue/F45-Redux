// Self-test, started from the command line (no headset needed):
//   -f45-autotest day|night         wait for the Hub, check the registration, load the level as the sandbox panel does,
//                                   check it, take pictures from fixed viewpoints, and log "[F45] autotest: N passed, M failed"
//   -f45-autotest-out <folder>      where the pictures go (default: <BepInEx>\f45_autotest)
//   -f45-autotest-return            then leave through the pause menu's "Return To Hub", check that the Hub is clean, and quit
//   -f45-autotest flinger           4.2: the Thing Flinger in the Vendo, spawned in the game's own Indoor Range, then the
//                                   Hub again, and quit (AutotestVendo.cs)
//   -f45-autotest lights            4.3: H3VR's flashlights in the Vendo, spawned, switched, attached to a gun, and held
//                                   in the game's own Indoor Range, one in Spooky 45 Range, then the Hub, and quit
//                                   (AutotestLights.cs)
//   -f45-autotest loop              4.3: a level and the Hub, over and over in one start, each step of each cycle
//                                   logged with its number and the time, for the crash on leaving a level, then quit
//                                   (AutotestLoop.cs)
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using BepInEx;
using Footlong;
using Footlong.Content;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.Profiling;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace F45Redux
{
    public partial class Autotest : MonoBehaviour
    {
        static string _variant, _out;
        static bool _return;
        static readonly HashSet<SceneDef> GridSeen = new HashSet<SceneDef>();
        int pass, fail, n;
        readonly List<string> lines = new List<string>();

        static string Arg(string name)
        {
            var a = Environment.GetCommandLineArgs();
            for (int i = 0; i < a.Length - 1; i++) if (a[i] == name) return a[i + 1];
            return null;
        }

        internal static void MaybeStart(Plugin plugin)
        {
            var a = Environment.GetCommandLineArgs();
            if (Array.IndexOf(a, "-f45-autotest") < 0) return;
            if (TileTest.Armed) return;          // 4.3.1: a -f45-stage run is the tile's own self-test (AutotestTile.cs)
            _variant = (Arg("-f45-autotest") ?? "day").ToLowerInvariant();
            if (_variant != "day" && _variant != "night" && _variant != "indoor" && _variant != "flinger" && _variant != "lights" && _variant != "loop") _variant = "day";
            _out = Arg("-f45-autotest-out") ?? Path.Combine(Paths.BepInExRootPath, "f45_autotest");
            _return = Array.IndexOf(a, "-f45-autotest-return") >= 0;
            ReadBenchArgs();
            ReadShotArgs();          // 4.3.1: -f45-stage shot, the one-time screenshot (AutotestShot.cs)
            // a silent run (someone else using the PC): this mod's sounds play through Unity's listener
            if (Array.IndexOf(a, "-f45-autotest-mute") >= 0) AudioListener.volume = 0f;
            // the player keeps running when the window loses focus (someone else using the PC): the self-test only
            Application.runInBackground = true;
            var go = new GameObject("F45 autotest");
            DontDestroyOnLoad(go);
            go.AddComponent<Autotest>();
            Plugin.Log.LogInfo($"[F45] autotest armed: {_variant}, pictures to {_out}, return {_return}");
        }

        internal static void NoteGridItem(SceneDef def) { if (def != null) GridSeen.Add(def); }

        void Log(string s) { Plugin.Log.LogInfo("[F45] " + s); lines.Add(s); }

        void Check(string what, bool ok, string detail)
        {
            n++;
            if (ok) pass++; else fail++;
            Log($"check {n:00} {(ok ? "PASS" : "FAIL")} {what}: {detail}");
        }

        // ---- watchdog: every stage has a realtime limit; a stuck stage ends the run with a nonzero exit code
        string stage = "start";
        float stageStart, stageLimit = 600f;
        static volatile int beat;
        static volatile bool finished;
        bool tripped;

        void Stage(string name, float limit = 60f)
        {
            stage = name; stageStart = Time.realtimeSinceStartup; stageLimit = limit;
            Log($"stage: {name} (limit {limit:F0} s)");
        }

        void Update()
        {
            beat++;
            if (tripped || finished) return;
            // 4.3: the game pauses itself when its window loses focus (someone else using the PC), and the grab checks then
            // wait until the watchdog trips (a night run stood 7 minutes). Unpaused at once, logged, except while leaving
            // through the pause menu, which pauses on purpose
            if (Pause.IsPaused && !Application.isFocused && stage != "returning to the Hub")
            {
                Pause.ForceUnpauseGame();
                focusPauses++;
                Log($"the window lost focus and the game paused itself during stage '{stage}': unpaused ({focusPauses} so far)");
            }
            if (Time.realtimeSinceStartup - stageStart > stageLimit)
            {
                tripped = true;
                Check("watchdog", false, $"stage '{stage}' took more than {stageLimit:F0} s (time scale {Time.timeScale}, focused {Application.isFocused})");
                Summary();
                finished = true;
                Application.Quit(3);
            }
        }

        void StartThreadWatchdog()
        {
            // if frames stop altogether, a thread notices (no Unity calls from it) and ends the process
            var t = new System.Threading.Thread(() =>
            {
                int last = beat; var since = DateTime.UtcNow;
                while (!finished)
                {
                    System.Threading.Thread.Sleep(5000);
                    if (beat != last) { last = beat; since = DateTime.UtcNow; continue; }
                    if ((DateTime.UtcNow - since).TotalSeconds > 120)
                    {
                        try
                        {
                            lines.Add($"watchdog: no frame for 120 s during stage '{stage}'; {pass} passed, {fail} failed so far");
                            File.WriteAllLines(Path.Combine(_out, $"F45_{_variant}_autotest.txt"), lines);
                            Plugin.Log.LogError("[F45] watchdog: no frame for 120 s during stage '" + stage + "'; exiting");
                            FlushLogs();
                        }
                        catch (Exception) { }
                        System.Environment.Exit(4);
                    }
                }
            }) { IsBackground = true, Name = "F45 autotest watchdog" };
            t.Start();
        }

        void Start() { stageStart = Time.realtimeSinceStartup; StartThreadWatchdog(); StartCoroutine(Run()); }

        int focusPauses;

        /// <summary>4.3: the game closed before the run's end (a day run quit during the grab stage and left no summary):
        /// one failed check and the summary line, so such a run never reads as clean</summary>
        void OnApplicationQuit()
        {
            if (finished) return;
            finished = true;
            Check("the self-test ran to its end", false, $"the game quit during stage '{stage}' (window focused {Application.isFocused}, paused {Pause.IsPaused}, {focusPauses} focus pause(s) undone)");
            Summary();
        }

        static SceneSettings Settings() => FindAnyObjectByType<SceneSettings>();

        static bool Settled() => Singleton<Player>.I != null && !FLSceneManager.IsLoadingNewScene && FLSceneManager._loadingScreen == null && Settings() != null;

        static bool InHub()
        {
            var s = Settings();
            if (s == null || s.SceneDef == null) return false;
            try { return s.SceneDef == CommonSceneDefs.Hub; } catch (Exception) { return false; }
        }

        IEnumerator Run()
        {
            Directory.CreateDirectory(_out);
            Stage("waiting for the Hub", 600f);
            Log($"autotest {_variant}: waiting for the Hub");
            float t0 = Time.realtimeSinceStartup;
            while (!(Settled() && InHub()))
            {
                if (Time.realtimeSinceStartup - t0 > 600f) { Log("autotest: the Hub never came up (10 minutes)"); Summary(); yield break; }
                yield return new WaitForSecondsRealtime(0.5f);
            }
            yield return new WaitForSecondsRealtime(4f);
            Log($"Hub is up after {Time.realtimeSinceStartup - t0:F0} s");

            Stage("registration checks");
            // ---- registration, as the sandbox panel sees it
            var all = ContentLoadManager.GetAssetsOfType<SceneDef>().ToList();
            var sandbox = ExternalReference<GameModeDef>.Create(Registration.SandboxModeRef).GetAsset();
            foreach (var v in Registration.Variants)
            {
                Registration.Defs.TryGetValue(v, out var def);
                Check($"{v} level registered", def != null && all.Contains(def),
                      def == null ? "no SceneDef (" + Registration.LastError + ")" : $"'{def.Name}' guid {def.Guid} ref {def.RefId}");
                if (def == null) continue;
                bool listed = !(def.GameMode != sandbox) && def.ShowInMainMenu;
                Check($"{v} passes the sandbox panel's filter", listed, $"game mode {(def.GameMode != null ? def.GameMode.name : "null")}, ShowInMainMenu {def.ShowInMainMenu}");
                Check($"{v} thumbnail", def.Icon != null && def.Icon.texture != null,
                      def.Icon != null ? $"{def.Icon.texture.width}x{def.Icon.texture.height}" : "none");
                var deref = ExternalReference<SceneDef>.Create(def.RefId.RefId).GetAsset();
                Check($"{v} reference resolves", deref == def, def.RefId.RefId);
            }
            var panels = Resources.FindObjectsOfTypeAll<SandboxPanel>().Where(p => p != null && p.gameObject.scene.IsValid()).ToList();
            Check("the Hub's sandbox panel lists both", panels.Count == 0 || Registration.Defs.Values.All(GridSeen.Contains),
                  panels.Count == 0 ? "no sandbox panel in this Hub (filter check above stands in)" : $"{GridSeen.Count(d => Registration.Defs.ContainsValue(d))} of 2 grid items made");
            // 4.3: after a first start that converted the levels, the placeholder tile is gone from every panel
            if (BuildingTile.Shown > 0)
            {
                int tilesLeft = panels.Sum(p => p.GetComponentsInChildren<Transform>(true).Count(t => t != null && t.name == BuildingTile.TileName && t.gameObject.activeSelf));
                Check("the sandbox panel's placeholder tile was shown while converting and the levels replaced it", tilesLeft == 0 && BuildingTile.Removed > 0 && Registration.Defs.Values.All(GridSeen.Contains),
                      $"shown {BuildingTile.Shown}, removed {BuildingTile.Removed}, still in a panel {tilesLeft}; both levels in the grid {Registration.Defs.Values.All(GridSeen.Contains)}");
            }
            else Log("placeholder tile: not shown in this run (the levels were converted already, or no sandbox panel was up while converting)");
            // ---- the Hub's lighting, to compare after coming back
            var hub = Snap();

            // ---- comparison run: the game's own Indoor Range (the scene this mod borrows), in and back out, nothing built
            if (_variant == "indoor")
            {
                yield return StartCoroutine(PlainIndoorRange(all));
                yield break;
            }
            // ---- 4.2: the Thing Flinger from the Vendo in the game's own Indoor Range (AutotestVendo.cs)
            if (_variant == "flinger")
            {
                yield return StartCoroutine(VendoFlingerRun(all));
                yield break;
            }
            // ---- 4.3: H3VR's flashlights from the Vendo, the Indoor Range and Spooky 45 Range (AutotestLights.cs)
            if (_variant == "lights")
            {
                yield return StartCoroutine(LightsRun(all));
                yield break;
            }
            // ---- 4.3: a level and the Hub, over and over, for the crash on leaving a level (AutotestLoop.cs)
            if (_variant == "loop")
            {
                yield return StartCoroutine(LoopRun(all));
                yield break;
            }

            // ---- load, through the call the sandbox panel's grinder makes
            var target = ExternalReference<SceneDef>.Create(Registration.RefIdOf(_variant)).GetAsset();
            if (target == null) { Log("autotest: level not registered, stopping"); Summary(); yield break; }
            Stage("loading the level");
            Log($"loading '{target.Name}' (FLSceneManager.SceneTransitionAsync, as SosigGrinder does)");
            float tl = Time.realtimeSinceStartup;
            FLSceneManager.SceneTransitionAsync(target, target.GameMode != null && target.GameMode.KeepPlayerStateFromHub, true);
            while (LevelBuilder.Current == null || !(LevelBuilder.Current.Built || LevelBuilder.Current.Failed))
            {
                if (Time.realtimeSinceStartup - tl > 300f) { Check("level built", false, "not built after 5 minutes"); Summary(); yield break; }
                yield return null;
            }
            var b = LevelBuilder.Current;
            var st = b.Stats;
            if (_shot || _reel)
            {
                // 4.3.1: the screenshot or the reel alone (AutotestShot.cs, AutotestReel.cs), then quit
                Stage(_reel ? "reel" : "screenshot", _reel ? 3600f : 1200f);
                yield return StartCoroutine(Guard(_reel ? "reel" : "screenshot", _reel ? ReelRun(b) : ShotRun(b)));
                Summary();
                finished = true;
                yield return new WaitForSecondsRealtime(1f);
                Application.Quit();
                yield break;
            }
            // 3.8.3: the benchmark holds physics still from the moment the level is built, so the props and the items stay at
            // the poses the level and the vault file give them (round 2's two loads differed where they had settled)
            if (_bench) { benchPhysicsMode = Physics.simulationMode; Physics.simulationMode = SimulationMode.Script; }
            yield return new WaitForSecondsRealtime(3f);
            double levelUp = Time.realtimeSinceStartup - tl;
            Log($"level up {levelUp:F1} s after the transition began (build {st.BuildSeconds:F1} s, cache read {st.CacheReadSeconds:F1} s, {st.CacheBytes / 1048576} MB)");
            if (_bench)
            {
                // 3.8: the benchmark alone (AutotestBench.cs)
                Stage("benchmark", 3600f);
                yield return StartCoroutine(Guard("benchmark", Benchmark(b, levelUp)));
            }
            else {
            Stage("level checks");
            LevelChecks(b, st);
            Stage("frame time");
            yield return StartCoroutine(FrameTime());
            Stage("pictures", 120f);
            yield return StartCoroutine(Pictures(b));
            Stage("lighting checks", 120f);
            yield return StartCoroutine(LightingChecks(b));
            if (b.Variant == "night")
            {
                Stage("night lighting and the Vendo lamp", 240f);
                yield return StartCoroutine(Guard("night lighting and the Vendo lamp", NightChecks(b)));
            }
            Stage("behavior checks", 180f);
            yield return StartCoroutine(Guard("behavior checks", Behaviour(b)));
            Stage("bullet paths", 60f);
            yield return StartCoroutine(Guard("bullet paths", BulletPaths(b)));
            Stage("steel and gong sounds", 60f);
            yield return StartCoroutine(Guard("steel hit sounds", SteelChecks(b)));
            Stage("grab and bin checks", 420f);
            yield return StartCoroutine(Guard("grab and bin checks", GrabAndBinChecks(b)));
            Stage("clay thrower checks", 240f);
            yield return StartCoroutine(Guard("clay thrower checks", FlingerChecks(b)));
            Stage("settings and fog checks", 120f);
            yield return StartCoroutine(Guard("settings and fog checks", SettingsChecks(b)));
            Stage("shadows, AO, and post-processing", 300f);
            yield return StartCoroutine(Guard("shadows, AO, and post-processing", ShadingChecks(b)));
            if (_benchAlso)
            {
                Stage("benchmark", 3600f);
                yield return StartCoroutine(Guard("benchmark", Benchmark(b, levelUp)));
            }
            }
            Summary();

            if (!_return) { finished = true; yield break; }
            // ---- back to the Hub through the pause menu's button 0 ("Return To Hub")
            int passBefore = pass, failBefore = fail;
            var created = new List<UnityEngine.Object>(b.Created);
            var levelSky = b.SkyMaterial;
            string rootName = b.gameObject.name;
            var pm = Singleton<Player>.I != null ? Singleton<Player>.I.PauseMenu : null;
            Stage("returning to the Hub");
            // 3.1: the game pauses itself when the window loses focus (Footlong.Pause, a count) and drops the unpause if
            // focus returns during a scene transition (BlockPauseUnpause), which left round 4's day run paused at time
            // scale 0 with the Hub load stalled. So the test waits for focus and clears a focus-loss pause first.
            float tf = Time.realtimeSinceStartup;
            while (!Application.isFocused && Time.realtimeSinceStartup - tf < 30f) yield return new WaitForSecondsRealtime(0.5f);
            if (Pause.IsPaused)
            {
                Log($"the game was still paused before leaving (window focused {Application.isFocused}; a focus loss during the run pauses it): unpaused");
                Pause.ForceUnpauseGame();
                yield return null;
            }
            Log("leaving through the pause menu's Return To Hub");
            if (pm == null) Check("pause menu", false, "no pause menu");
            else
            {
                Pause.PauseGame();          // what the menu button does: pause, which opens the pause menu
                yield return new WaitForSecondsRealtime(0.5f);
                pm.ButtonAction(0);         // "Return To Hub" (no confirmation, as in the game's outdoor sandboxes)
            }
            float tr = Time.realtimeSinceStartup;
            yield return new WaitForSecondsRealtime(1f);
            while (!(Settled() && InHub()))
            {
                if (Time.realtimeSinceStartup - tr > 300f) break;
                yield return new WaitForSecondsRealtime(0.5f);
            }
            yield return new WaitForSecondsRealtime(4f);
            Check("back in the Hub", InHub(), $"{Time.realtimeSinceStartup - tr:F0} s");
            var now = Snap();
            var gHub = SnapGraphics();
            Check("the game's quality and URP settings as before the level", gHub.Same(graphicsInLevel), $"{gHub} (in the level: {graphicsInLevel})");
            ShadingGoneCheck();
            LampGoneCheck();
            Check("fog as the Hub had it", now.fog == hub.fog && Mathf.Abs(now.fogDensity - hub.fogDensity) < 1e-5f && Near(now.fogColor, hub.fogColor),
                  $"fog {now.fog} density {now.fogDensity:G4} (Hub before: {hub.fog} {hub.fogDensity:G4})");
            Check("ambient as the Hub had it", now.ambientMode == hub.ambientMode && Near(now.ambientUp, hub.ambientUp),
                  $"{now.ambientMode} up {now.ambientUp} (before {hub.ambientMode} {hub.ambientUp})");
            Check("skybox as the Hub had it", now.skybox == hub.skybox && (levelSky == null || now.skybox != levelSky),
                  $"{(now.skybox ? now.skybox.name : "none")} (before {(hub.skybox ? hub.skybox.name : "none")})");
            Check("reflection as the Hub had it", now.reflMode == hub.reflMode && now.reflTex == hub.reflTex, $"{now.reflMode}");
            int left = created.Count(o => o != null);
            Check("no leftover objects", GameObject.Find(rootName) == null && LevelBuilder.Current == null && left == 0,
                  $"{created.Count} created assets, {left} still alive; level root {(GameObject.Find(rootName) == null ? "gone" : "still there")}");
            {
                var props = FindObjectsByType<F45Prop>(FindObjectsInactive.Include, FindObjectsSortMode.None);
                var panelButtons = FindObjectsByType<F45PanelButton>(FindObjectsInactive.Include, FindObjectsSortMode.None);
                Check("nothing of the clay thrower left", F45Flinger.Current == null && props.Length == 0 && panelButtons.Length == 0,
                      $"thrower {(F45Flinger.Current == null ? "gone" : "still there")}, {props.Length} props or thrown copies, {panelButtons.Length} panel buttons alive");
            }
            var again = ContentLoadManager.GetAssetsOfType<SceneDef>().ToList();
            Check("levels still registered", Registration.Defs.Values.All(again.Contains), $"{again.Count} scene defs");
            Log($"autotest return: {pass - passBefore} passed, {fail - failBefore} failed");
            Summary();
            finished = true;
            yield return new WaitForSecondsRealtime(1f);
            Application.Quit();
        }

        // For comparing logs: load the stock Indoor Range the way the sandbox panel does, stay 20 s, return to the Hub
        // the way the wrist menu does (the Indoor Range has no pause-menu Return To Hub), then quit as the level runs do.
        IEnumerator PlainIndoorRange(List<SceneDef> all)
        {
            var indoor = all.FirstOrDefault(d => d != null && d.Guid == Registration.BorrowedGuid && !Registration.Defs.ContainsValue(d));
            Check("stock Indoor Range found", indoor != null, indoor != null ? $"'{indoor.Name}' guid {indoor.Guid}" : "no SceneDef with guid " + Registration.BorrowedGuid);
            if (indoor == null) { Summary(); yield break; }
            Stage("loading the Indoor Range", 90f);
            Log($"loading '{indoor.Name}' (FLSceneManager.SceneTransitionAsync, as SosigGrinder does); the mod builds nothing here");
            float tl = Time.realtimeSinceStartup;
            FLSceneManager.SceneTransitionAsync(indoor, indoor.GameMode != null && indoor.GameMode.KeepPlayerStateFromHub, true);
            yield return new WaitForSecondsRealtime(1f);
            while (!(Settled() && !InHub()))
            {
                if (Time.realtimeSinceStartup - tl > 300f) break;
                yield return new WaitForSecondsRealtime(0.5f);
            }
            Check("Indoor Range loaded", Settled() && !InHub() && LevelBuilder.Current == null, $"{Time.realtimeSinceStartup - tl:F0} s, mod level built: {LevelBuilder.Current != null}");
            yield return new WaitForSecondsRealtime(20f);
            Stage("returning to the Hub");
            Log("returning to the Hub (FLSceneManager.SceneTransitionAsync(Hub), as the wrist menu does)");
            float tr = Time.realtimeSinceStartup;
            FLSceneManager.SceneTransitionAsync(CommonSceneDefs.Hub, keepPlayerState: false, keepPlayerHealth: false);
            yield return new WaitForSecondsRealtime(1f);
            while (!(Settled() && InHub()))
            {
                if (Time.realtimeSinceStartup - tr > 300f) break;
                yield return new WaitForSecondsRealtime(0.5f);
            }
            yield return new WaitForSecondsRealtime(4f);
            Check("back in the Hub", InHub(), $"{Time.realtimeSinceStartup - tr:F0} s");
            Summary();
            finished = true;
            yield return new WaitForSecondsRealtime(1f);
            Application.Quit();
        }

        static bool Near(Color a, Color b) => Mathf.Abs(a.r - b.r) + Mathf.Abs(a.g - b.g) + Mathf.Abs(a.b - b.b) < 0.003f;

        struct Lighting
        {
            public bool fog; public float fogDensity; public Color fogColor; public AmbientMode ambientMode; public Color ambientUp;
            public Material skybox; public DefaultReflectionMode reflMode; public Texture reflTex;
        }

        static Lighting Snap() => new Lighting
        {
            fog = RenderSettings.fog, fogDensity = RenderSettings.fogDensity, fogColor = RenderSettings.fogColor,
            ambientMode = RenderSettings.ambientMode, ambientUp = Env.Eval(RenderSettings.ambientProbe, Vector3.up),
            skybox = RenderSettings.skybox, reflMode = RenderSettings.defaultReflectionMode, reflTex = RenderSettings.customReflectionTexture,
        };

        void LevelChecks(LevelBuilder b, BuildStats st)
        {
            var data = Plugin.Scene;
            int mask = b.Mask;
            Check("level built", b.Built && !b.Failed, b.Failed ? b.Failure : $"{st.BuildSeconds:F1} s, {st.Errors} error(s) logged");
            long expectTris = 0; int expectRend = 0;
            bool lod0 = Plugin.CfgLodMode.Value == "Lod0";
            foreach (var r in data.renderers)
                if ((r.mask & mask) != 0 && (!lod0 || r.lod == null || r.lod[1] == 0) && (r.space != "body" || Plugin.CfgTargets.Value)) { expectRend++; expectTris += r.tris; }
            Check("meshes and triangles", st.Renderers == expectRend && st.Triangles == expectTris,
                  $"{st.Renderers} renderers ({expectRend} in the cache), {st.Triangles:N0} triangles ({expectTris:N0}), {st.LodGroups} LOD groups");
            Check("materials", st.Materials == data.materials.Count && st.MaterialFallbacks == data.materials.Count(m => m.fallback),
                  $"{st.Materials} created, {st.MaterialFallbacks} fell back to a default (cache marks {data.materials.Count(m => m.fallback)}); shader {(Materials.FootlongStandard() != null ? "found" : "MISSING")}");
            long gpu = st.TextureBytes;
            foreach (var o in b.Created) if (o is Cubemap c) gpu += SkyBytes(c);
            Check("textures", st.Textures == data.textures.Count && st.TextureFailures == 0,
                  $"{st.Textures} loaded, {st.TextureFailures} failed; {st.TextureBytes / 1048576} MB of texture data, about {gpu / 1048576} MB on the GPU with the sky and reflection cubemaps (compressed formats, sizes as uploaded)");
            var types = string.Join(", ", st.ColliderTypes.Select(kv => kv.Key + " " + kv.Value));
            int expectCol = data.colliders.Count(c => (c.mask & mask) != 0 && (c.body_path == null || Plugin.CfgTargets.Value));
            Check("colliders", st.Colliders == expectCol, $"{st.Colliders} ({expectCol} in the cache): {types}");
            Check("surface materials", st.SurfacesAssigned == st.Colliders && st.SurfaceFallbacks == 0,
                  $"{st.SurfacesAssigned} SurfaceMaterial components, {st.SurfaceFallbacks} names not found (fell back to Concrete_Solid)");
            if (b.Vendo != null)
            {
                var flat = new Vector3(b.Vendo.transform.position.x - b.KioskPos.x, 0, b.Vendo.transform.position.z - b.KioskPos.z);
                float yaw = Vector3.SignedAngle(Vector3.forward, Vector3.ProjectOnPlane(b.Vendo.transform.forward, Vector3.up), Vector3.up);
                Physics.SyncTransforms();
                var vb = LevelBuilder.ColliderBounds(b.Vendo);
                int overlaps = 0;
                foreach (var pb in b.PropBounds(data)) if (pb.Intersects(vb)) overlaps++;
                var vp = b.Vendo.transform.position;
                var toV = vp - b.SpawnPos; toV.y = 0;
                var downrange = Env.V3(data.points.spawn.forward); downrange.y = 0;
                float cone = Vector3.Angle(downrange, toV);
                var toS = b.SpawnPos - vp; toS.y = 0;
                float facing = Vector3.Angle(Vector3.ProjectOnPlane(b.Vendo.transform.forward, Vector3.up), toS);
                bool ground = false;
                foreach (var gh in Physics.RaycastAll(vp + Vector3.up * 1f, Vector3.down, 3f, ~0, QueryTriggerInteraction.Ignore))
                    if (gh.collider != null && !gh.collider.transform.IsChildOf(b.Vendo.transform) && gh.collider.gameObject.layer == 3 && Mathf.Abs(gh.point.y - vp.y) < 0.15f) ground = true;
                Check("Vendo beside the spawn", overlaps == 0 && toV.magnitude < 3.5f && cone > LevelBuilder.ForwardCone && facing < 30f && ground,
                      $"Vendo {vp}, {toV.magnitude:F1} m from the spawn, {cone:F0} degrees from downrange (outside {LevelBuilder.ForwardCone:F0}), facing the spawn within {facing:F0} degrees, " +
                      $"on the ground: {ground}, overlapping props: {overlaps} ({b.VendoPlacement}; H3VR's kiosk stood at {b.KioskPos})");
            }
            else Check("Vendo at the kiosk's place", false, "no Vendo");
            var p = Singleton<Player>.I;
            var ppos = p != null ? p.transform.position : Vector3.zero;
            Check("player at the spawn", p != null && Vector3.Distance(new Vector3(ppos.x, 0, ppos.z), new Vector3(b.SpawnPos.x, 0, b.SpawnPos.z)) < 1f,
                  $"player {ppos}, spawn {b.SpawnPos} (H3VR reset point {Env.V3(data.points.spawn.pos)})");
            // the level's own layer only (the first run's ray hit the player's capsule)
            bool down = Physics.Raycast(b.SpawnPos + Vector3.up * 2f, Vector3.down, out var hit, 10f, 1 << 3, QueryTriggerInteraction.Ignore);
            Check("ground below the spawn", down && hit.distance > 0.5f && hit.distance < 5f,
                  down ? $"hit {hit.collider.name} at {hit.distance:F2} m (layer {hit.collider.gameObject.layer}, surface {(hit.collider.GetComponent<SurfaceMaterial>() != null ? hit.collider.GetComponent<SurfaceMaterial>().Def?.name : "none")})" : "nothing");
            int tHit = 0, tAll = 0;
            var eye = b.SpawnPos + Vector3.up * 1.6f;
            var sb = new System.Text.StringBuilder();
            foreach (var t in data.points.targets ?? new List<TargetPoint>())
            {
                tAll++;
                var tp = Env.V3(t.pos);
                var dir = tp - eye;
                if (Physics.Raycast(eye, dir.normalized, out var th, dir.magnitude + 1f, ~0, QueryTriggerInteraction.Ignore) && Vector3.Distance(th.point, tp) < 0.8f)
                    tHit++;
                else sb.Append($" {t.name}@{tp} blocked by {(th.collider ? th.collider.name : "nothing")};");
            }
            Check("raycasts to the steel targets", tAll == 0 || tHit >= tAll * 0.7f, $"{tHit} of {tAll} reach the target{sb}");
            bool nm = NavMesh.SamplePosition(b.SpawnPos, out var nh, 3f, NavMesh.AllAreas);
            Check("nav mesh", !Plugin.CfgNavMesh.Value || (b.NavMeshBuilt && nm),
                  Plugin.CfgNavMesh.Value ? $"built {b.NavMeshBuilt} in {st.NavMeshSeconds:F1} s, {st.NavMeshTriangles} triangles, spawn {(nm ? "on it" : "not on it")}" : "off in config");
            bool night = b.Variant == "night";
            Check("sky and lighting", RenderSettings.skybox != null && RenderSettings.skybox == b.SkyMaterial && (night || RenderSettings.sun != null),
                  $"skybox {(RenderSettings.skybox ? RenderSettings.skybox.name : "none")} (shader from {st.SkyShaderSource}), sun {(RenderSettings.sun ? RenderSettings.sun.name + " " + RenderSettings.sun.intensity : "none")}, {st.Lights} light(s), ambient up {st.AmbientUp} down {st.AmbientDown}, {st.LightProbesOverwritten} light probes set");
            Check("reflections", b.Probe != null && b.Probe.isActiveAndEnabled && b.Probe.texture != null,
                  b.Probe != null ? $"reflection probe {b.Probe.mode}, cubemap {(b.Probe.texture != null ? b.Probe.texture.name + " " + b.Probe.texture.width : "none")}, size {b.Probe.size.x}" : "no reflection probe");
            if (night)
            {
                Light spot = b.VendoLamp;
                float dist = spot != null ? Vector3.Distance(spot.transform.position, b.SpawnPos + Vector3.up) : -1f;
                bool moonOn = b.Moon != null && b.Moon.isActiveAndEnabled && RenderSettings.sun == b.Moon;
                // 3.3: no moon unless asked for (H3VR has none); the lamp is H3VR's spot, the night's one light
                Check("night lights: H3VR's lamp, no moon", spot != null && spot.isActiveAndEnabled && spot.intensity > 0 && dist < spot.range && (Plugin.CfgNightMoon.Value > 0f ? moonOn : b.Moon == null && RenderSettings.sun == null),
                      (moonOn ? $"moon (Lighting.NightMoon {Plugin.CfgNightMoon.Value}) intensity {b.Moon.intensity}, color {b.Moon.color}, aim {b.Moon.transform.forward}; " : $"no moon (Lighting.NightMoon {Plugin.CfgNightMoon.Value}), main light {(RenderSettings.sun != null ? RenderSettings.sun.name : "none")}; ") +
                      (spot != null ? $"lamp: {spot.type} at {spot.transform.position}, aim {spot.transform.forward}, range {spot.range}, angle {spot.spotAngle} (inner {spot.innerSpotAngle}), intensity {spot.intensity}, color {spot.color}, {dist:F1} m from the player's chest, moved out of the Vendo: {b.MovedLights > 0}" : "no lamp"));
            }
            else
                Check("no lamp by day (H3VR's day scene has only the sun)", b.VendoLamp == null && b.SceneLights.All(l => l == null || l.type == LightType.Directional),
                      $"{b.SceneLights.Count(l => l != null && l.type != LightType.Directional)} spot or point light(s); sun {(RenderSettings.sun != null ? RenderSettings.sun.name : "none")}");
            Check("fog", night ? !RenderSettings.fog : (RenderSettings.fog && Mathf.Abs(RenderSettings.fogDensity - b.AppliedFogDensity) < 1e-6f),
                  $"fog {RenderSettings.fog} {RenderSettings.fogMode} density {RenderSettings.fogDensity:G4} color {RenderSettings.fogColor}");
            Check("Indoor Range stripped", st.StripMissing.Count == 0 && st.UnknownRoots.Count == 0,
                  $"off: [{string.Join(", ", st.Stripped)}]; missing: [{string.Join(", ", st.StripMissing)}]; unknown: [{string.Join(", ", st.UnknownRoots)}]");
            var pm = p != null ? p.PauseMenu : null;
            bool btn = pm != null && pm.buttons != null && pm.buttons.Length > 0 && pm.buttons[0] != null && pm.buttons[0].activeSelf && pm.buttonActions[0] != null;
            Check("pause menu Return To Hub", btn, btn ? pm.buttonLabels[0].text : "button 0 not set");
            Check("steel targets", !Plugin.CfgTargets.Value || (st.Bodies > 0 && st.Joints > 0), $"{st.Bodies} bodies, {st.Joints} joints");
            int wantTargets = data.bodies.Count(x => (x.mask & mask) != 0 && !x.prop);
            int stands = data.bodies.Count(x => (x.mask & mask) != 0 && !x.prop && x.path.StartsWith("SteelTargets/"));
            Check("all of H3VR's steel targets", !Plugin.CfgTargets.Value || st.Bodies == wantTargets,
                  $"{st.Bodies} of {wantTargets} target bodies built ({stands} on the steel stands H3VR ships switched off)");
            var props = (data.props ?? new List<PropInfo>()).Where(x => (x.mask & mask) != 0).ToList();
            int wantShards = data.bodies.Count(x => (x.mask & mask) != 0 && x.prop && x.shardOf != null);
            Check("vault props", !Plugin.CfgTargets.Value || (st.Props == props.Count && st.Shards == wantShards && props.Count > 0),
                  $"{st.Props} of {props.Count} props, {st.Shards} of {wantShards} shard pieces: " +
                  string.Join(", ", props.GroupBy(x => x.id).Select(g => $"{g.Key} x{g.Count()}")));
            int baseLayers = data.materials.Count(x => x.name.Contains("_layer") && !x.name.Contains("_mix"));
            int mixes = data.materials.Count(x => x.name.Contains("_mix"));
            Check("ground at full resolution, blended", baseLayers > 0 && mixes > 0,
                  $"{baseLayers} opaque ground layers and {mixes} alpha-tested blend overlays with H3VR's tiling textures at full resolution ({data.materials.Count(x => x.name.Contains("_layer") && x.normal >= 0)} with normal maps)");
            Check("ambience", Plugin.CfgAmbience.Value != "H3VR" || st.AmbiencePlaying || data.ambience == null, $"{Plugin.CfgAmbience.Value}: {(st.AmbiencePlaying ? "playing" : "not playing")}");
            Check("camera draw distance", b.HeadCamera != null && b.HeadCamera.farClipPlane >= Plugin.CfgDrawDistance.Value - 1f,
                  b.HeadCamera != null ? $"{b.HeadCamera.name} far clip {b.HeadCamera.farClipPlane}" : "no head camera");
        }

        IEnumerator FrameTime()
        {
            float sum = 0, max = 0; int frames = 0;
            float until = Time.realtimeSinceStartup + 5f;
            while (Time.realtimeSinceStartup < until)
            {
                yield return null;
                float dt = Time.unscaledDeltaTime;
                sum += dt; frames++;
                if (dt > max) max = dt;
            }
            float avg = frames > 0 ? sum / frames * 1000f : 0;
            Check("frame time", avg > 0 && avg < 50f, $"{avg:F1} ms average, {max * 1000f:F1} ms worst over {frames} frames");
            // (the profiler's graphics-driver figure reads 0 in this release player, so it is not reported)
            Check("memory", true, $"managed {GC.GetTotalMemory(false) / 1048576} MB, Unity allocated {Profiler.GetTotalAllocatedMemoryLong() / 1048576} MB, reserved {Profiler.GetTotalReservedMemoryLong() / 1048576} MB");
        }

        IEnumerator Pictures(LevelBuilder b)
        {
            var sp = b.SpawnPos;
            var views = new List<(string, Vector3, Vector3, float)>
            {
                ("spawn_downrange", sp + new Vector3(0, 1.7f, 0), sp + new Vector3(0, 1.2f, 25f), 70f),
                ("targets", sp + new Vector3(0, 1.6f, 0), TargetCenter(b, sp), 35f),
                ("overview", new Vector3(sp.x, sp.y + 60f, sp.z - 50f), sp + new Vector3(0, 0, 30f), 65f),
                ("behind", sp + new Vector3(0, 1.7f, 0), sp + new Vector3(0, 1.5f, -25f), 70f),
                ("foliage", sp + new Vector3(4f, 1.5f, 1f), sp + new Vector3(-4f, 1.0f, 6f), 60f),
                ("sky", sp + new Vector3(0, 1.7f, 0), sp + new Vector3(0, 1.7f, 0) + SkyDir(), 80f),
            };
            views.Add(("ground_close", sp + new Vector3(0, 1.7f, 0), sp + new Vector3(0, 0, 2f), 60f));
            // H3VR's clay-thrower pad, from above (its top read dark in runs 2.0 and 2.1)
            views.Add(("pad_top", new Vector3(6.4f, 2.6f, 2.2f), new Vector3(6.4f, 0.1f, 4.4f), 70f));
            views.Add(("tables_behind", sp + new Vector3(0.9f, 1.6f, 0.4f), sp + new Vector3(0, 0.7f, -1.9f), 60f));
            var standPts = Plugin.Scene.bodies.Where(x => (x.mask & b.Mask) != 0 && x.path.StartsWith("SteelTargets/") && Vector3.Distance(Env.V3(x.pos), sp) < 20f).Select(x => Env.V3(x.pos)).ToList();
            if (standPts.Count > 0)
            {
                var c = Vector3.zero; foreach (var q in standPts) c += q; c /= standPts.Count;
                views.Add(("steel_stands", sp + new Vector3(0, 1.6f, 0), c, 70f));
            }
            // H3VR2 stand-ins for H3VR's vault items (spawned asynchronously when the level was built)
            int wanted = b.Stats.ItemsWanted, resolved = b.Stats.ItemsResolved, spawned = b.Stats.ItemsSpawned;
            Check("vault items", !Plugin.CfgItems.Value || (wanted > 0 && resolved == wanted && spawned == resolved),
                  $"{wanted} wanted, {resolved} resolved to H3VR2 item definitions, {spawned} spawned; " + string.Join("; ", VaultItems.Report));
            if (b.Vendo != null)
            {
                var v = b.Vendo.transform;
                views.Insert(1, ("vendo", v.position + v.forward * 3.2f + Vector3.up * 1.6f, v.position + Vector3.up * 1.1f, 60f));
            }
            foreach (var (name, from, to, fov) in views)
                yield return StartCoroutine(Picture(b, name, from, to, fov));
            // from the firing point toward the targets, as a player standing there sees them, with readings of the ground just
            // ahead and of the plates (sRGB levels out of 255, the way the pictures are judged)
            var plates = new List<Vector3>();
            foreach (var t in Plugin.Scene.points.targets ?? new List<TargetPoint>()) plates.Add(Env.V3(t.pos));
            var groundNear = new List<Vector3>();
            for (int i = -1; i <= 1; i++) groundNear.Add(new Vector3(sp.x + i * 0.8f, sp.y, sp.z + 3f));
            readings = new List<(string, List<Vector3>)> { ("ground 3 m ahead", groundNear), ("plates", plates) };
            yield return StartCoroutine(Picture(b, "firing_line", sp + new Vector3(0, 1.7f, 0), TargetCenter(b, sp), 60f));
            readings = null;

            // (3.3: the night lamp's pool is measured in the stage "night lighting and the Vendo lamp", AutotestNight.cs)
            // steel plates: lit as painted steel (metal off), so the targets view must not be black where they hang
            int metalOff = 0, metalOn = 0;
            foreach (var o in b.Created)
            {
                var m = o as Material;
                if (m == null || !m.HasProperty("_OccRoughMetal")) continue;
                if (m.name.IndexOf("TargetMetal", StringComparison.OrdinalIgnoreCase) < 0) continue;
                if (m.GetColor("_OccRoughMetal").b <= 0.01f) metalOff++; else metalOn++;
            }
            Check("steel plates not metallic", metalOn == 0, $"{metalOff} target-metal material(s) with metal off, {metalOn} still metallic");
        }

        double lastMean = -1;
        float pictureFar;          // 3.3: a far clip for the pictures other than the level's draw distance (0: the draw distance)
        List<(string, List<Vector3>)> readings;
        readonly Dictionary<string, double> lastReadings = new Dictionary<string, double>();

        static Vector3 OnGround(LevelBuilder b, float x, float z)
        {
            foreach (var h in Physics.RaycastAll(new Vector3(x, 60f, z), Vector3.down, 200f, 1 << 3, QueryTriggerInteraction.Ignore))
                if (h.collider != null && h.collider.transform.IsChildOf(b.transform) && h.collider.GetComponentInParent<Rigidbody>() == null) return h.point;
            return new Vector3(x, 0f, z);
        }

        /// <summary>a HitSummary as the game's ballistics would hand it to IGetHit.OnHit (no hit events: the relay then
        /// takes the incident energy), built by reflection because the struct is read-only</summary>
        static Footlong.Ballistics.HitSummary FakeHit(Vector3 point, Vector3 velocity, float massKg, Vector3 normal)
        {
            object box = default(Footlong.Ballistics.HitSummary);
            var t = typeof(Footlong.Ballistics.HitSummary);
            void Set(string f, object v) { var fi = t.GetField(f, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic); if (fi != null) fi.SetValue(box, v); }
            Set("AveragePoint", point); Set("AverageNormal", normal); Set("AverageVelocity", velocity); Set("TotalMass", massKg);
            Set("TotalEnergy", 0.5f * massKg * velocity.sqrMagnitude);
            Set("Hits", new Unity.Collections.NativeArray<Footlong.Ballistics.ProjectileEvent>(0, Unity.Collections.Allocator.Persistent));
            return (Footlong.Ballistics.HitSummary)box;
        }

        static void Shoot(Collider c, Vector3 from, float massKg, float speed)
        {
            var p = c.bounds.center;
            var dir = (p - from).normalized;
            var hit = FakeHit(p, dir * speed, massKg, -dir);
            // only the mod's relay: the game's SurfaceMaterial (also an IGetHit) reads the projectile's ECS entity, which
            // a hand-built hit does not have (2.5's run: "The entity does not exist" ended the behavior checks)
            var relay = c.GetComponent<F45HitRelay>();
            if (relay != null) ((Footlong.Ballistics.IGetHit)relay).OnHit(in hit);
            try { hit.Hits.Dispose(); } catch (Exception) { }
        }

        /// <summary>2.9.3: the billboard systems (dust, mist) of a spawned effect: live particles, a material on the
        /// intended shader (the one F45Fx chose), transparent, the blend it was made for (alpha: SrcAlpha /
        /// OneMinusSrcAlpha; additive: SrcAlpha / One), no alpha test, emission, camera fade, soft particles, or
        /// distortion, and full visibility from 0.3 m to 1 km by URP's own fade formula</summary>
        static (bool ok, int live, string detail) BillboardsLive(GameObject root)
        {
            if (root == null) return (false, 0, "effect gone");
            var sb = new System.Text.StringBuilder(); bool ok = true; int live = 0, systems = 0;
            var want = F45Fx.ParticleShader();
            foreach (var ps in root.GetComponentsInChildren<ParticleSystem>(true))
            {
                var r = ps.GetComponent<ParticleSystemRenderer>();
                if (r == null || r.renderMode == ParticleSystemRenderMode.Mesh) continue;
                systems++;
                var m = r.sharedMaterial;
                var why = new List<string>();
                if (!r.enabled) why.Add("renderer off");
                if (m == null) why.Add("no material");
                else
                {
                    if (want == null || m.shader != want) why.Add($"shader {m.shader?.name} (intended {want?.name})");
                    if (!m.HasProperty("_Surface") || m.GetFloat("_Surface") != 1f) why.Add("not transparent");
                    F45Fx.BlendOf.TryGetValue(m, out var bl);
                    var src = m.HasProperty("_SrcBlend") ? (BlendMode)(int)m.GetFloat("_SrcBlend") : (BlendMode)(-1);
                    var dst = m.HasProperty("_DstBlend") ? (BlendMode)(int)m.GetFloat("_DstBlend") : (BlendMode)(-1);
                    var wantDst = bl == "additive" ? BlendMode.One : BlendMode.OneMinusSrcAlpha;
                    if (bl == null) why.Add("not made by the mod's billboard path");
                    if (src != BlendMode.SrcAlpha || dst != wantDst) why.Add($"blend {src}/{dst} (intended SrcAlpha/{wantDst} for {bl})");
                    foreach (var k in new[] { "_ALPHATEST_ON", "_EMISSION" }.Concat(F45Fx.ViewKeywords)) if (m.IsKeywordEnabled(k)) why.Add(k + " on");
                    foreach (var z in new[] { 0.3f, 1f, 2f, 3f, 5f, 10f, 30f, 100f, 1000f }) if (F45Fx.Visibility(m, z) < 0.999f) { why.Add($"faded to {F45Fx.Visibility(m, z):F2} at {z} m"); break; }
                    if (m.renderQueue < 2501) why.Add("queue " + m.renderQueue);
                }
                live += ps.particleCount;
                if (why.Count > 0) ok = false;
                sb.Append($"{ps.name}: {ps.particleCount} live, {(m != null ? m.name : "no material")} {(why.Count == 0 ? "ok" : string.Join(", ", why))}; ");
            }
            if (systems == 0) { ok = false; sb.Append("no billboard systems"); }
            if (live == 0) { ok = false; sb.Append("no live particles"); }
            return (ok, live, sb.ToString());
        }

        // ---- the props' behavior (items 1, 4-6, 8, 9, and the standees)
        IEnumerator Behaviour(LevelBuilder b)
        {
            var sp = b.SpawnPos;
            // magazines and clips: their round counts against H3VR's stored rounds (capped at the stand-in's capacity)
            {
                var sb = new System.Text.StringBuilder(); bool ok = VaultItems.LoadedList.Count > 0;
                foreach (var l in VaultItems.LoadedList)
                {
                    int n = VaultItems.RoundCount(l.Go);
                    ok &= n == l.Expected && l.Expected > 0;
                    sb.Append($"{l.Id} ({l.Container}): {n} of {l.Expected} expected [{l.Note}]; ");
                }
                Check("magazines and clips loaded as in H3VR", ok, VaultItems.LoadedList.Count + " containers: " + sb);
            }
            // a bullet through the game's hit interface (IGetHit.OnHit, as ProjectileCbHitSend calls it): a .45 ACP
            // ball round (14.9 g at 253 m/s, 477 J) on a large clay pot, a soda can, and a standee's head
            int fx0 = F45Fx.Spawned, snd0 = F45Sfx.Played;
            var pot = b.Shatters.FirstOrDefault(x => x.Info.body.Contains("ClayPotLarge") && x.Info.node == "" && !x.Shattered);
            if (pot != null)
            {
                var col = pot.GetComponentsInChildren<Collider>(false).FirstOrDefault(c => c.GetComponent<F45HitRelay>() != null);
                int shardsBefore = pot.Shards.Count(x => x != null && x.activeInHierarchy);
                var potAt = pot.transform.position;
                if (col != null) Shoot(col, col.bounds.center + new Vector3(0, 0.3f, -3f), 0.0149f, 253f);
                // the dust and chips at 0.15 s and 0.4 s, from 1.4 m, with what each particle system holds
                float tHit = Time.realtimeSinceStartup;
                var view = potAt + new Vector3(0.9f, 0.6f, -1.0f);
                string dustDetail = "not measured"; bool dustOk = false;
                foreach (var (tag, at) in new[] { ("pot_break_015", 0.15f), ("pot_break_040", 0.40f) })
                {
                    while (Time.realtimeSinceStartup - tHit < at - 0.03f) yield return null;
                    yield return StartCoroutine(Picture(b, tag, view, potAt + Vector3.up * 0.25f, 60f));
                    foreach (var spn in pot.Info.spawn)
                    {
                        var fxo = F45Fx.LastSpawned.TryGetValue(spn.fx, out var fo) ? fo : null;
                        Log($"{tag} ({Time.realtimeSinceStartup - tHit:F2} s): effect {Plugin.Scene.breakables.fx[spn.fx].name}: {F45Fx.Describe(fxo)}");
                        // the dust: the pot's effect with billboard systems, judged at the first picture (lifetime 0.25-0.5 s)
                        if (tag == "pot_break_015" && fxo != null && fxo.GetComponentsInChildren<ParticleSystemRenderer>(true).Any(r => r.renderMode != ParticleSystemRenderMode.Mesh))
                        {
                            var (ok, live, det) = BillboardsLive(fxo);
                            dustOk = ok; dustDetail = $"{Plugin.Scene.breakables.fx[spn.fx].name} at {Time.realtimeSinceStartup - tHit:F2} s: {det}";
                        }
                    }
                }
                Check("pot dust cloud: live particles, the intended particle material, visible at any distance", dustOk, dustDetail);
                Log("particle shader: " + F45Fx.ParticleShaderName);
                // a shard flung onto the ground at 5 m/s or more breaks again at once by H3VR's own rule (C cut-off 0):
                // released means active or itself shattered
                int active = pot.Shards.Count(x => x != null && (x.activeInHierarchy || x.GetComponents<F45Shatter>().Any(q => q.Shattered)));
                int again = pot.Shards.Count(x => x != null && x.GetComponents<F45Shatter>().Any(q => q.Shattered));
                bool fx = F45Fx.LastSpawned.Count > 0 && F45Fx.Spawned > fx0;
                int ps = 0; foreach (var kv in F45Fx.LastSpawned) if (kv.Value != null) foreach (var q in kv.Value.GetComponentsInChildren<ParticleSystem>()) ps += q.particleCount;
                Check("a clay pot breaks when shot (game hit call)", pot.Shattered && !pot.gameObject.activeSelf && active == pot.Shards.Count && fx && F45Sfx.Played > snd0,
                      $"{(col != null ? col.name : "no collider")}: shattered {pot.Shattered}, pot body {(pot.gameObject.activeSelf ? "still there" : "gone")}, shards released {active} of {pot.Shards.Count} (before {shardsBefore}; {again} broke again on landing), " +
                      $"effects spawned {F45Fx.Spawned - fx0} ({ps} particles alive; shader {F45Fx.ParticleShaderName}; notes: {string.Join("; ", F45Fx.Notes.Take(3))}), sounds started {F45Sfx.Played - snd0} (last {F45Sfx.Last}); relay: {F45HitRelay.Last}");
            }
            else Check("a clay pot breaks when shot (game hit call)", false, "no large clay pot found");
            // 2.9.3: the dust from shooting distance (7 m), a second large pot, before and 0.15 s after (logged: the clay
            // dust is a soft, short puff whose reading depends on the background; the material check above is the guard)
            var pot2 = b.Shatters.FirstOrDefault(x => x.Info.body.Contains("ClayPotLarge") && x.Info.node == "" && !x.Shattered && x != pot);
            if (pot2 != null)
            {
                var c2 = pot2.GetComponentsInChildren<Collider>(false).FirstOrDefault(c => c.GetComponent<F45HitRelay>() != null);
                var p2 = pot2.transform.position;
                var far = p2 + new Vector3(2.5f, 1.2f, -6.4f);
                var pts = new List<Vector3> { p2 + Vector3.up * 0.3f, p2 + new Vector3(0.25f, 0.35f, 0), p2 + new Vector3(-0.25f, 0.35f, 0), p2 + Vector3.up * 0.55f };
                readings = new List<(string, List<Vector3>)> { ("cloud", pts) };
                yield return StartCoroutine(Picture(b, "pot_break_far_before", far, p2 + Vector3.up * 0.3f, 40f));
                lastReadings.TryGetValue("cloud", out var before);
                if (c2 != null) Shoot(c2, c2.bounds.center + new Vector3(0, 0.3f, -3f), 0.0149f, 253f);
                float t2 = Time.realtimeSinceStartup;
                while (Time.realtimeSinceStartup - t2 < 0.12f) yield return null;
                yield return StartCoroutine(Picture(b, "pot_break_far_015", far, p2 + Vector3.up * 0.3f, 40f));
                readings = null;
                lastReadings.TryGetValue("cloud", out var after);
                Log($"pot_break_far: cloud reading {before:F1}/255 before, {after:F1}/255 after; distance {Vector3.Distance(far, p2):F1} m; shattered {pot2.Shattered}");
            }
            var can = b.SodaCans.FirstOrDefault(x => x != null);
            if (can != null)
            {
                int fx1 = F45Fx.Spawned, snd1 = F45Sfx.Played;
                var col = can.GetComponentsInChildren<Collider>(false).FirstOrDefault(c => c.GetComponent<F45HitRelay>() != null);
                var at = can.transform.position;
                // a 5.56 ball round (4 g at 940 m/s, 1,767 J): above H3VR's 400 J the can explodes into mist
                if (col != null) Shoot(col, at + new Vector3(0, 0.1f, -3f), 0.004f, 940f);
                float tCan = Time.realtimeSinceStartup;
                while (Time.realtimeSinceStartup - tCan < 0.12f) yield return null;
                yield return StartCoroutine(Picture(b, "can_mist_015", at + new Vector3(0.9f, 0.6f, -1.0f), at + Vector3.up * 0.1f, 60f));
                var mistRoot = F45Fx.LastSpawned.TryGetValue(can.Info.explosion, out var mo) ? mo : null;
                Log($"can_mist_015 ({Time.realtimeSinceStartup - tCan:F2} s): {F45Fx.Describe(mistRoot)}");
                {
                    var (ok, live, det) = BillboardsLive(mistRoot);
                    Check("can mist: live particles, the intended particle material, visible at any distance", ok, $"at {Time.realtimeSinceStartup - tCan:F2} s: {det}");
                }
                yield return new WaitForSecondsRealtime(0.3f);
                int ps = 0; GameObject mist = null;
                if (F45Fx.LastSpawned.TryGetValue(can.Info.explosion, out mist) && mist != null) foreach (var q in mist.GetComponentsInChildren<ParticleSystem>()) ps += q.particleCount;
                Check("a soda can bursts into mist when shot (game hit call)", can == null && F45SodaCan.Exploded > 0 && mist != null && ps > 0 && F45Sfx.Played > snd1,
                      $"can {(can == null ? "gone" : "still there")}, exploded {F45SodaCan.Exploded}, mist effect {(mist != null ? mist.name + " with " + ps + " particles" : "none")}, sounds {F45Sfx.Played - snd1} ({F45Sfx.Last}); relay: {F45HitRelay.Last}");
                // a weaker hit on a second can: H3VR crumples it and it sprays
                var can2 = b.SodaCans.FirstOrDefault(x => x != null);
                if (can2 != null)
                {
                    var c2 = can2.GetComponentsInChildren<Collider>(false).FirstOrDefault(c => c.GetComponent<F45HitRelay>() != null);
                    if (c2 != null) Shoot(c2, can2.transform.position + new Vector3(0, 0.1f, -3f), 0.0026f, 330f);     // .22 LR: 142 J
                    yield return new WaitForSecondsRealtime(0.3f);
                    Log($"second can after a 142 J hit: {(can2 != null ? can2.LastEvent : "gone")} (H3VR: below 200 J it crumples and sprays)");
                }
                // 2.9.3: the mist seen from shooting distance (7 m; 2.9.2's clouds faded out beyond 1.5-3 m): the same
                // viewpoint before and 0.15 s after a 5.56 hit on a third can, read at the cloud
                // 3.1: the cloud is read where it shows: the pixels within 0.6 m of the can that brighten by 16/255 or more
                // between the two pictures (round 3: the cloud sat at the can's height, +67/255 over 2,200 pixels, while
                // the old fixed points 0.15-0.5 m above the can read +1). Done for this can under the current
                // post-processing, and for a fourth can under the other mode, so the two can be compared.
                string postNow = F45Graphics.CfgPost.Value;
                var used = new List<F45SodaCan> { can2 };
                foreach (var mode in new[] { postNow, postNow == "H3VR" ? "H3VR2" : "H3VR" })
                {
                    var can3 = b.SodaCans.FirstOrDefault(x => x != null && !used.Contains(x));
                    if (can3 == null) { Log($"can mist under {mode}: no can left"); continue; }
                    used.Add(can3);
                    if (F45Graphics.CfgPost.Value != mode) { F45Graphics.CfgPost.Value = mode; yield return null; yield return null; }
                    var c3 = can3.GetComponentsInChildren<Collider>(false).FirstOrDefault(c => c.GetComponent<F45HitRelay>() != null);
                    var at3 = can3.transform.position;
                    var far = at3 + new Vector3(2.5f, 1.2f, -6.4f);
                    string suffix = mode == postNow ? "" : "_" + mode.ToLowerInvariant();
                    yield return StartCoroutine(Picture(b, "can_mist_far_before" + suffix, far, at3 + Vector3.up * 0.3f, 40f));
                    var beforePx = lastPixels; var vp = lastVP;
                    int ex3 = can3.Info.explosion;
                    if (c3 != null) Shoot(c3, at3 + new Vector3(0, 0.1f, -3f), 0.004f, 940f);
                    float t3 = Time.realtimeSinceStartup;
                    while (Time.realtimeSinceStartup - t3 < 0.12f) yield return null;
                    yield return StartCoroutine(Picture(b, "can_mist_far_015" + suffix, far, at3 + Vector3.up * 0.3f, 40f));
                    var afterPx = lastPixels;
                    var r3 = F45Fx.LastSpawned.TryGetValue(ex3, out var m3) ? m3 : null;
                    var bl3 = BillboardsLive(r3);
                    var (area, meanUp, peak) = MistBlob(beforePx, afterPx, vp, lastW, lastH, at3, 0.6f);
                    Check($"can mist visible from 7 m (picture before and after, read at the cloud){(mode == postNow ? "" : $", also under {mode} post-processing")}",
                          bl3.live > 0 && area >= 300 && meanUp >= 16.0,
                          $"post-processing {mode}: within 0.6 m of the can {area} pixels brightened by 16/255 or more, by {meanUp:F1}/255 on average (peak {peak:F0}) (pass: at least 300 pixels, at least 16/255 on average), {bl3.live} live mist particles; distance {Vector3.Distance(far, at3):F1} m");
                }
                if (F45Graphics.CfgPost.Value != postNow) { F45Graphics.CfgPost.Value = postNow; yield return null; }
            }
            else Check("a soda can bursts into mist when shot (game hit call)", false, "no soda can");
            // a standee's part: H3VR's UberShatterable per part (head here): off, its shards loose
            var head = b.Shatters.FirstOrDefault(x => x.Info.body.Contains("WoodStandee") && x.Info.node.EndsWith("HotDogSoldier_Head") && !x.Shattered);
            if (head != null)
            {
                var col = head.GetComponentsInChildren<Collider>(false).FirstOrDefault(c => c.GetComponent<F45HitRelay>()?.Shatter == head);
                var standee = b.BodiesByPath.TryGetValue(head.Info.body, out var srb) ? srb : null;
                var before = standee != null ? standee.position : Vector3.zero;
                if (col != null) Shoot(col, col.bounds.center + new Vector3(0, 0, -3f), 0.0149f, 253f);
                yield return new WaitForSecondsRealtime(0.6f);
                int loose = head.Shards.Count(x => x != null && x.activeInHierarchy && x.GetComponent<Rigidbody>() != null && !x.GetComponent<Rigidbody>().isKinematic);
                bool coreOff = head.Core.All(g => g == null || !g.activeSelf);
                // 4.3: a piece that is not loose is named with its state, so a failure says which piece and why (one night
                // run read 4 of 5 with no more to go on)
                var notLoose = head.Shards.Where(x => !(x != null && x.activeInHierarchy && x.GetComponent<Rigidbody>() != null && !x.GetComponent<Rigidbody>().isKinematic))
                    .Select(x =>
                    {
                        if (x == null) return "a piece destroyed";
                        var rb = x.GetComponent<Rigidbody>();
                        var sh = x.GetComponent<F45Shatter>();
                        return $"{x.name}: active {x.activeSelf} (in hierarchy {x.activeInHierarchy}, parent {(x.transform.parent != null ? x.transform.parent.name : "none")}), " +
                               $"{(rb == null ? "no rigidbody" : $"kinematic {rb.isKinematic}, asleep {rb.IsSleeping()}")}, at {x.transform.position}{(sh != null ? $", itself shattered {sh.Shattered} ({sh.LastCollision ?? "no damaging collision"})" : "")}";
                    }).ToList();
                Check("a standee's part breaks off when shot (game hit call)", head.Shattered && coreOff && loose == head.Shards.Count && loose > 0 && standee != null && standee.isKinematic && Vector3.Distance(before, standee.position) < 0.01f,
                      $"{head.Info.node}: shattered {head.Shattered}, part mesh off {coreOff}, {loose} of {head.Shards.Count} pieces loose, standee kinematic {standee?.isKinematic} and still (moved {(standee != null ? Vector3.Distance(before, standee.position) : -1):F3} m)" +
                      (notLoose.Count > 0 ? "; not loose: " + string.Join("; ", notLoose) : ""));
            }
            else Check("a standee's part breaks off when shot (game hit call)", false, "no standee part");
            // pots dropped from a height (H3VR: impact speed (max 10) x the other mass (5 for the ground) - 20, x 40, against 1000; with the pot's drag 0.45 that needs a fall of about 5.7 m)
            var drops = b.Shatters.Where(x => x.Info.node == "" && x.Info.body.Contains("ClayPot") && !x.Shattered && x.RB != null).Take(2).ToList();
            if (drops.Count == 2)
            {
                var spot1 = OnGround(b, sp.x + 2.5f, sp.z + 3f); var spot2 = OnGround(b, sp.x - 2.5f, sp.z + 3f);
                Drop(drops[0], spot1 + Vector3.up * 10f);
                Drop(drops[1], spot2 + Vector3.up * 0.4f);
                // game time, not real time: 2.7.1's run lost the window's focus during this wait, the game paused itself
                // (Pause on focus loss, time scale 0), and the pots hung in the air for the whole real-time wait
                var path = new System.Text.StringBuilder();
                float g0 = Time.time, r0 = Time.realtimeSinceStartup, lastLog = -1f; bool paused = false;
                while (Time.time - g0 < 4f && Time.realtimeSinceStartup - r0 < 60f)
                {
                    if (Time.timeScale == 0f) paused = true;
                    float gt = Time.time - g0;
                    if (gt - lastLog >= 0.25f && drops[0] != null && drops[0].RB != null && !drops[0].Shattered)
                    { lastLog = gt; path.Append($"{gt:F2}s y {drops[0].RB.position.y:F2} v {drops[0].RB.linearVelocity.y:F1}; "); }
                    if (drops[0].Shattered && Time.time - g0 > 2f) break;
                    yield return null;
                }
                Check("a pot dropped from 10 m breaks, one dropped from 0.4 m does not", drops[0].Shattered && !drops[1].Shattered,
                      $"10 m: shattered {drops[0].Shattered} ({drops[0].LastCollision ?? "no damaging collision"}); 0.4 m: shattered {drops[1].Shattered} ({drops[1].LastCollision ?? "no damaging collision"}, integrity {drops[1].Integrity:F0}); " +
                      $"{Time.time - g0:F1} s of game time in {Time.realtimeSinceStartup - r0:F1} s real{(paused ? ", the game was paused for part of it" : "")}; 10 m pot: {path}");
            }
            else Check("a pot dropped from 10 m breaks, one dropped from 0.4 m does not", false, $"{drops.Count} pots free");
            // the far gong is static (H3VR: kinematic-locked)
            {
                var gong = b.BodiesByPath.Where(kv => kv.Key.Contains("SteelPlateGong")).Select(kv => kv.Value).ToList();
                var p0 = gong.Select(g => g.position).ToList();
                yield return new WaitForSecondsRealtime(4f);
                float moved = 0f; for (int i = 0; i < gong.Count; i++) moved = Mathf.Max(moved, Vector3.Distance(p0[i], gong[i].position));
                Check("the far gong does not move", gong.Count > 0 && moved < 0.001f && gong.All(g => g.isKinematic), $"{gong.Count} gong(s), kinematic {string.Join(",", gong.Select(g => g.isKinematic))}, moved {moved:F4} m over 4 s");
            }
        }

        /// <summary>runs a test coroutine; an exception fails a check instead of silently ending the remaining tests</summary>
        IEnumerator Guard(string name, IEnumerator inner)
        {
            while (true)
            {
                object cur;
                try
                {
                    if (!inner.MoveNext()) yield break;
                    cur = inner.Current;
                }
                catch (Exception e) { Check(name + " ran to the end", false, "threw " + e.GetType().Name + ": " + e.Message + " at " + (e.StackTrace ?? "").Split('\n').FirstOrDefault()); yield break; }
                yield return cur;
            }
        }

        // ---- bullet paths (2.7 headset report: bullets vanished around the far gong): H3VR2's projectiles ray-cast
        // with the scene's BallisticsEventManager.LayerMask and QueryTriggerInteraction.Ignore (ResolveFlightJob), and
        // are frozen and deleted outside the GlobalProjectileDelete box (BallisticFreezeSystem). From the firing point,
        // to the gong and to ground points every 10 m out to 200 m at five lateral offsets: the box must hold the whole
        // path, and the first hit must be the target (or level ground hiding it), solid, with a SurfaceMaterial.
        IEnumerator BulletPaths(LevelBuilder b)
        {
            yield return null;
            int mask = -1;
            var bem = FindObjectsByType<Footlong.Ballistics.BallisticsEventManager>(FindObjectsSortMode.None).FirstOrDefault();
            if (bem != null) mask = bem.LayerMask.value;
            var del = FindAnyObjectByType<Footlong.Ballistics.Content.GlobalProjectileDelete>();
            bool haveBox = LevelBuilder.ReadProjectileBounds(del, out var box);
            var fp = b.SpawnPos + new Vector3(0f, 1.6f, 0f);
            var gongSteel = b.Steels.FirstOrDefault(x => x != null && x.Info.body.Contains("SteelPlateGong"));
            var targets = new List<(string name, Vector3 at, Transform want)>();
            if (gongSteel != null) targets.Add(("gong", gongSteel.GetComponentsInChildren<Collider>().Where(c => !c.isTrigger).Select(c => c.bounds.center).DefaultIfEmpty(gongSteel.transform.position).First(), gongSteel.transform));
            foreach (var z in Enumerable.Range(1, 20).Select(i => i * 10f))
                foreach (var x in new[] { -30f, -15f, 0f, 15f, 30f })
                    targets.Add(($"ground ({x:F0}, {z:F0})", OnGround(b, b.SpawnPos.x + x, b.SpawnPos.z + z), null));
            int ok = 0, hidden = 0, outBox = 0, bad = 0;
            var problems = new System.Text.StringBuilder(); var blockers = new System.Text.StringBuilder();
            string gongLine = "gong path: not cast";
            foreach (var (name, at, want) in targets)
            {
                if (!haveBox || !box.Contains(fp) || !box.Contains(at)) { outBox++; problems.Append($"{name} {at}: outside the bullet box; "); continue; }
                var dir = at - fp; float len = dir.magnitude;
                if (!Physics.Raycast(fp, dir / len, out var h, len + 2f, mask, QueryTriggerInteraction.Ignore))
                { bad++; problems.Append($"{name}: nothing hit; "); continue; }
                var hc = h.collider;
                bool target = want != null ? hc.transform.IsChildOf(want) : Vector3.Distance(h.point, at) < 0.6f;
                bool surface = hc.GetComponent<Footlong.SurfaceMaterial>() != null;
                bool ours = hc.transform.IsChildOf(b.transform);
                bool levelGround = ours && hc.gameObject.layer == 3 && hc.attachedRigidbody == null;     // H3VR's own scenery colliders
                // something one can see: a renderer on the collider's object, its parents, or its body
                var owner = hc.attachedRigidbody != null ? hc.attachedRigidbody.transform : hc.transform.parent;
                bool visible = hc.GetComponentsInParent<Renderer>().Any(r => r.enabled) || (owner != null && owner.GetComponentsInChildren<Renderer>().Any(r => r.enabled))
                               || (b.Vendo != null && hc.transform.IsChildOf(b.Vendo.transform));
                string what = $"{hc.name} (layer {hc.gameObject.layer}, trigger {hc.isTrigger}, surface {(surface ? hc.GetComponent<Footlong.SurfaceMaterial>().Def?.name : "none")}, level's {ours}, visible {visible}, size {hc.bounds.size}) at {h.distance:F1} m of {len:F1}";
                if (want != null) gongLine = $"gong path: first hit {what}, {(target ? "the gong" : "NOT the gong")}";
                if (target) ok++;
                else if (want == null && !hc.isTrigger && (levelGround || visible)) { hidden++; blockers.Append($"{name}: {what}; "); }   // terrain or a visible object in between, as in H3VR
                else { bad++; problems.Append($"{name}: first hit {what}; "); }
            }
            bool gongOk = gongLine.Contains("the gong") && !gongLine.Contains("NOT the gong");
            Check("bullets reach the gong and the ground out to 200 m", haveBox && outBox == 0 && bad == 0 && ok > 0 && gongOk,
                  $"{gongLine}; bullet box {(haveBox ? box.min + ".." + box.max : "not found")} (the Indoor Range's was {b.ProjectileBoundsBefore.min}..{b.ProjectileBoundsBefore.max}), layer mask 0x{mask:X8}, triggers ignored; " +
                  $"{targets.Count} paths: {ok} reach their target, {hidden} stopped first by terrain or a visible object, {outBox} leave the box, {bad} by something invisible or a trigger; {problems}");
            Log("bullet paths stopped by terrain or a visible object: " + blockers);
        }

        // ---- the steel's ring (H3VR's ReactiveSteelTarget): the far gong hit by a .45 ball round, as heard at the spawn
        IEnumerator SteelChecks(LevelBuilder b)
        {
            var gong = b.Steels.FirstOrDefault(x => x != null && x.Info.body.Contains("SteelPlateGong"));
            if (gong == null) { Check("the far gong rings as in H3VR", false, $"no gong steel component ({b.Steels.Count} steel targets)"); yield break; }
            var relay = gong.GetComponentsInChildren<F45HitRelay>(true).FirstOrDefault(r => r.Steel == gong);
            int r0 = F45Steel.Rings;
            var d = new F45Damage { Class = F45DamageClass.Projectile, TotalKinetic = 477f, Blunt = 238f, Piercing = 238f, Point = gong.transform.position, HitNormal = -Vector3.forward, StrikeDir = Vector3.forward };
            if (relay != null) relay.Apply(d);
            yield return new WaitForSecondsRealtime(0.2f);
            AudioSettings pool = null; Plugin.Scene.breakables.pools?.TryGetValue(gong.Info.pool ?? "", out pool);
            var head = Footlong.Singleton<Footlong.Player>.I != null ? Footlong.Singleton<Footlong.Player>.I.Head.position : b.SpawnPos;
            float dist = Vector3.Distance(gong.transform.position, head);
            float att = F45Sfx.Attenuation(pool, dist);
            float heard = gong.LastVolume * att * Plugin.CfgEffectsVolume.Value;
            float wantDelay = dist / 343f + 0.04f;
            var clipNames = string.Join("/", gong.Info.audio.clips.Select(i => Plugin.Scene.breakables.sfx[i].name));
            Check("the far gong rings as in H3VR", F45Steel.Rings > r0 && gong.LastClip != null && clipNames.Contains(gong.LastClip) && Mathf.Abs(gong.LastDelay - wantDelay) < 0.01f && F45Sfx.LastPool == gong.Info.pool && heard > 0.02f,
                  $"{gong.LastClip} (H3VR: {clipNames}) through pool {F45Sfx.LastPool} (min {pool?.minDistance} max {pool?.maxDistance} m, rolloff {pool?.rolloff}), volume {gong.LastVolume:F3} (H3VR range {gong.Info.audio.volume[0]}-{gong.Info.audio.volume[1]} x energy factor), delay {gong.LastDelay:F3} s (expected {wantDelay:F3} for {dist:F1} m), " +
                  $"attenuation at the head {att:F3}, heard volume {heard:F3} (floor 0.02, about -34 dB)");
            var sb = new System.Text.StringBuilder();
            foreach (var g in b.Steels.Where(x => x != null).GroupBy(x => string.Join("/", x.Info.audio.clips.Select(i => Plugin.Scene.breakables.sfx[i].name)) + " " + x.Info.pool + " vol " + string.Join("-", x.Info.audio.volume) + " pitch " + string.Join("-", x.Info.audio.pitch)))
                sb.Append($"{g.Count()} x {g.Key}; ");
            Log("steel hit sounds: " + sb);
        }

        IEnumerator GrabAndBinChecks(LevelBuilder b)
        {
            // ---- grabbing: the game's components on every pickup-allowed prop, and what the hands' own queries find
            string mask = LevelBuilder.HandMaskReport(out bool defIn, out bool trigIn);
            var p = Footlong.Singleton<Footlong.Player>.I;
            var hand = p != null ? p.LeftInteractionHand : null;
            int hm = hand != null ? hand.HoverMask.value : ~0;
            var groups = new Dictionary<string, (int n, int ok, int near, int far)>();
            int lost = 0;
            foreach (var g in b.Grabbables)
            {
                // props broken or deleted by the earlier checks are not counted
                if (g == null || g.RB == null || g.Broken || !g.gameObject.activeInHierarchy) { lost++; continue; }
                string id = g.name;
                bool comps = g.Throwable != null && g.Throwable.enabled && g.Interactable != null && g.Interactable.isActiveAndEnabled && g.Interactable.grabAllowed && g.Throwable.distantGrabbable;
                // near: the hand's overlap (InteractionHand.UpdateHovering) at the object's center
                bool near = false;
                foreach (var c in Physics.OverlapSphere(g.RB.worldCenterOfMass, 0.1f, hm, QueryTriggerInteraction.Collide))
                    if (c.attachedRigidbody == g.RB && g.RB.GetComponent<Footlong.Interactable>() != null) near = true;
                // far: the distance grab's ray from 3 m, then IDistantGrabbable.CanDistantGrab (as InteractionHand.Update)
                bool far = false;
                var from = g.RB.worldCenterOfMass + new Vector3(0f, 1.2f, -2.7f);
                foreach (var h in Physics.RaycastAll(from, (g.RB.worldCenterOfMass - from).normalized, 5f, hm, QueryTriggerInteraction.Collide))
                    if (h.rigidbody == g.RB && h.rigidbody.TryGetComponent<Footlong.IDistantGrabbable>(out var dg) && dg.CanDistantGrab(h.point)) far = true;
                groups.TryGetValue(id, out var t);
                groups[id] = (t.n + 1, t.ok + (comps ? 1 : 0), t.near + (near ? 1 : 0), t.far + (far ? 1 : 0));
            }
            bool all = b.Grabbables.Count > 0 && groups.Values.All(v => v.ok == v.n && v.near == v.n && v.far == v.n);
            Check("props grabbable with the game's hands (near and distance grab)", all,
                  $"{mask}; {lost} broken or deleted by earlier checks (not counted); " + string.Join("; ", groups.Select(kv => $"{kv.Key} x{kv.Value.n}: components {kv.Value.ok}, hand overlap finds {kv.Value.near}, distance-grab ray accepts {kv.Value.far}")));
            var plate = b.Grabbables.FirstOrDefault(g => g != null && g.name.Contains("SteelPlate10InchRound"));
            var locked = b.BodiesByPath.Where(kv => kv.Key.Contains("SteelPlateGong") || kv.Key.Contains("Destructobin") || kv.Key.Contains("_FoldingTable") || kv.Key.Contains("SteelRod"))
                .Count(kv => kv.Value != null && kv.Value.GetComponent<Footlong.Interactable>() != null);
            Check("the small rusty plate by the tree is grabbable; locked props are not", plate != null && groups.TryGetValue(plate.name, out var pg) && pg.ok == pg.n && locked == 0,
                  plate != null ? $"plate at {plate.transform.position}, Throwable {plate.Throwable != null}, distance grab {plate.Throwable?.distantGrabbable}; pickup-locked props with a grab component: {locked}" : "no 10-inch plate grabbable");
            var stand = b.Grabbables.FirstOrDefault(g => g != null && g.KinematicLocked);
            Check("standees: grabbable, kinematic until held (H3VR's kinematic lock)", stand != null && stand.RB.isKinematic && stand.Throwable.canDistantGrabWhileKinematic,
                  stand != null ? $"{stand.name}: kinematic {stand.RB.isKinematic}, distance-grab while kinematic {stand.Throwable.canDistantGrabWhileKinematic}" : "no standee grabbable");

            // ---- grab points and borrowed hand poses (Revision 2.9, src/AutotestGrips.cs); 2.6's distance-grab check runs there
            // on a prop whose grip entry is switched off (the mod's pull only acts on props without a grab point)
            yield return StartCoroutine(GripChecks(b));

            // ---- the trash bin: nothing went by itself before the test; an item and a prop pushed into its volume are deleted
            Log($"trash bin deletions before its test: {F45Bin.Destroyed} [{string.Join(", ", F45Bin.Log)}]");
            var bin = b.Bins.FirstOrDefault();
            if (bin != null)
            {
                var c = bin.GetComponent<BoxCollider>();
                var center = c.bounds.center;
                GameObject item = VaultItems.Spawned.FirstOrDefault(x => x != null && x.GetComponent<Footlong.Serialization.SerializableObjectRoot>() != null && VaultItems.RoundCount(x) < 0);
                var prop = b.SodaCans.FirstOrDefault(x => x != null);
                int before = F45Bin.Destroyed;
                bool hadItem = item != null, hadProp = prop != null;
                string itemName = hadItem ? item.name : "none", propName = hadProp ? prop.name : "none";
                foreach (var go in new[] { item, prop != null ? prop.gameObject : null })
                {
                    if (go == null) continue;
                    var rb = go.GetComponent<Rigidbody>();
                    if (rb != null) { rb.isKinematic = false; rb.position = center; rb.linearVelocity = Vector3.zero; }
                    go.transform.position = center;
                }
                Physics.SyncTransforms();
                yield return new WaitForSecondsRealtime(1.0f);
                Check("the trash bin deletes what is put in it", hadItem && hadProp && item == null && prop == null && F45Bin.Destroyed == before + 2,
                      $"item {itemName} {(item == null ? "deleted" : "still there")}, soda can {propName} {(prop == null ? "deleted" : "still there")}; deletions {F45Bin.Destroyed - before} (pass: exactly 2, each once); bin log: {string.Join(", ", F45Bin.Log)}");
            }
            else Check("the trash bin deletes what is put in it", false, "no bin volume");

            // ---- an explosion through the game's own code: an M67 spawned by Items.SpawnItemAsync and its HandGrenade's
            // Explode (FragExplosion fires its fragments at the hittables), next to a pot and a can moved 40 m off the range
            var pot = b.Shatters.FirstOrDefault(x => x.Info.node == "" && x.Info.body.Contains("ClayPot") && !x.Shattered && x.RB != null && x.isActiveAndEnabled);
            var can = b.SodaCans.FirstOrDefault(x => x != null);
            var farCan = b.SodaCans.FirstOrDefault(x => x != null && x != can);
            var def = Footlong.Content.ContentLoadManager.GetAssetsOfType<Footlong.Content.ItemDef>().FirstOrDefault(d => d != null && d.name == "Grenade_M67");
            if (pot != null && can != null && def != null)
            {
                var spot = OnGround(b, b.SpawnPos.x + 30f, b.SpawnPos.z + 30f);
                Drop(pot, spot + new Vector3(1.0f, 0.3f, 0f));
                var crb = can.GetComponent<Rigidbody>(); crb.position = spot + new Vector3(-1.0f, 0.2f, 0f); can.transform.position = crb.position; crb.linearVelocity = Vector3.zero;
                float farDist = (Plugin.Scene.breakables.blast?.radius ?? 10f) + 5f;
                if (farCan != null)
                {
                    var frb = farCan.GetComponent<Rigidbody>(); frb.position = OnGround(b, spot.x, spot.z + farDist) + new Vector3(0f, 0.2f, 0f); farCan.transform.position = frb.position; frb.linearVelocity = Vector3.zero;
                }
                Physics.SyncTransforms();
                yield return new WaitForSecondsRealtime(0.8f);
                int ex0 = Explosions.Noted, sh0 = F45Shatter.Count;
                GameObject gren = null; bool done = false;
                SpawnInto(def, spot + Vector3.up * 0.4f, g => { gren = g; done = true; });
                float t0 = Time.realtimeSinceStartup;
                while (!done && Time.realtimeSinceStartup - t0 < 10f) yield return null;
                var hg = gren != null ? gren.GetComponentInChildren<Footlong.HandGrenade>() : null;
                string how = "no HandGrenade";
                if (hg != null)
                {
                    var mi = typeof(Footlong.HandGrenade).GetMethod("Explode", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                    try { mi.Invoke(hg, null); how = "HandGrenade.Explode"; } catch (Exception e) { how = "Explode threw " + (e.InnerException ?? e).Message; }
                }
                yield return new WaitForSecondsRealtime(1.5f);
                string canState = can == null ? $"burst and gone ({F45SodaCan.Exploded} exploded in all)" : $"still there after {can.Hits} hit(s); last: {can.LastEvent ?? "never hit"}";
                bool farOk = farCan != null && farCan.BlastHits == 0;
                string farState = farCan == null ? "gone (it should not be)" : $"{farCan.BlastHits} blast hit(s), {farCan.Hits - farCan.BlastHits} fragment hit(s), last: {farCan.LastEvent ?? "never hit"}";
                Check("an explosion breaks a pot and bursts a can 1 m away, not one outside its radius (game explosion + H3VR blast)", pot.Shattered && can == null && farOk,
                      $"{how}; explosions noted {Explosions.Noted - ex0}, {Explosions.LastBlast}; shatters {F45Shatter.Count - sh0}; pot shattered {pot.Shattered}; can at 1 m {canState}; can at {farDist:F0} m {farState} (fragments may still reach it, as H3VR's shrapnel could; only the blast is checked); last hit anywhere: {F45HitRelay.Last}");
            }
            else Check("an explosion breaks a pot and bursts a can (game explosion)", false, $"pot {pot != null}, can {can != null}, Grenade_M67 item {def != null}");
        }

        static async void SpawnInto(Footlong.Content.ItemDef def, Vector3 at, Action<GameObject> done)
        {
            GameObject g = null;
            try { g = await Footlong.Items.SpawnItemAsync(def, at, Quaternion.identity); } catch (Exception e) { Plugin.Log.LogWarning("[F45] autotest spawn: " + e.Message); }
            done(g);
        }

        static void Drop(F45Shatter s, Vector3 at)
        {
            var rb = s.RB;
            rb.isKinematic = false;
            rb.linearVelocity = Vector3.zero; rb.angularVelocity = Vector3.zero;
            rb.position = at; rb.rotation = Quaternion.identity;
            s.transform.SetPositionAndRotation(at, Quaternion.identity);
            Physics.SyncTransforms();
        }

        // ---- item 2a / 2b: the ground at the center/surround boundary and the clay-thrower pad (H3VR: one even light)
        IEnumerator LightingChecks(LevelBuilder b)
        {
            Log($"materials without a normal map given a flat one: {Materials.FlatNormals}, moved to the normal-map keyword set: {Materials.Upgraded} (config FlatNormalMaps {Plugin.CfgFlatNormals.Value})");
            // light probes: what a renderer at the center and at a far ground piece samples
            var lp = LightmapSettings.lightProbes;
            foreach (var probePt in new[] { new Vector3(0, 1, 5), new Vector3(60, 5, 60), new Vector3(-90, 5, -40), new Vector3(150, 20, 150) })
            {
                LightProbes.GetInterpolatedProbe(probePt, null, out var sh);
                Log($"light probe at {probePt}: up {Env.Eval(sh, Vector3.up)}, side {Env.Eval(sh, Vector3.right)} (ambient probe up {Env.Eval(RenderSettings.ambientProbe, Vector3.up)}; {(lp != null ? lp.count : 0)} scene probes)");
            }
            // H3VR's Ground_Center spans x -23..23, z -17.4..34.8; outside it the inner ring starts
            var sides = new List<(string name, Vector3 from, Vector3 to, List<Vector3> inside, List<Vector3> outside)>();
            {
                var ins = new List<Vector3>(); var outs = new List<Vector3>();
                for (int i = -2; i <= 2; i++) { ins.Add(OnGround(b, 19.5f, 6f + i * 1.5f)); outs.Add(OnGround(b, 26.5f, 6f + i * 1.5f)); }
                var c = OnGround(b, 23f, 6f);
                sides.Add(("boundary_east", c + new Vector3(0f, 9f, -9f), c, ins, outs));
            }
            {
                var ins = new List<Vector3>(); var outs = new List<Vector3>();
                for (int i = -2; i <= 2; i++) { ins.Add(OnGround(b, i * 1.5f, -14f)); outs.Add(OnGround(b, i * 1.5f, -21f)); }
                var c = OnGround(b, 0f, -17.4f);
                sides.Add(("boundary_south", c + new Vector3(9f, 9f, 0f), c, ins, outs));
            }
            bool allOk = true; var sb = new System.Text.StringBuilder();
            // 3.1: this compares the ground's material on both sides of the boundary, so the sun shadows (trees fall on
            // one side) are switched off for these two pictures and put back after them
            string shadowBefore = F45Graphics.CfgShadow.Value;
            if (shadowBefore != F45Graphics.ShadowOffName) { F45Graphics.CfgShadow.Value = F45Graphics.ShadowOffName; yield return null; yield return null; }
            foreach (var (name, from, to, ins, outs) in sides)
            {
                readings = new List<(string, List<Vector3>)> { ("center side", ins), ("surround side", outs) };
                yield return StartCoroutine(Picture(b, name, from, to, 60f));
                readings = null;
                lastReadings.TryGetValue("center side", out var a); lastReadings.TryGetValue("surround side", out var o);
                double ratio = a > 0 ? o / a : 0;
                // 3.4: at night (H3VR's ambient only) both sides read 0-1/255, where a ratio means nothing: within 3/255
                bool ok = b.Variant == "night" ? a >= 0 && o >= 0 && System.Math.Abs(a - o) <= 3.0 : a > 0 && o > 0 && ratio > 0.7 && ratio < 1.43;
                allOk &= ok;
                sb.Append($"{name}: center side {a:F1}/255, surround side {o:F1}/255, ratio {ratio:F2}; ");
            }
            Check("ground brightness even across the center/surround boundary", allOk, sb + (b.Variant == "night" ? "(night: pass within 3/255 of each other; sun shadows off for these pictures)" : "(pass: the two sides within 30 % of each other; sun shadows off for these pictures)"));
            // the clay-thrower pad from above and from two sides, with its top and side faces read. 3.3: also with the sun
            // shadows off (this checks the pad's material and lighting, 2.4's dark top; with shadows on, the thrower's and
            // the trees' shadows fall on the read points)
            var padTop = new List<Vector3> { new Vector3(5.2f, 0.11f, 4.3f), new Vector3(6.2f, 0.11f, 4.0f), new Vector3(7.2f, 0.11f, 5.0f) };
            var padSouth = new List<Vector3> { new Vector3(6.0f, -0.25f, 2.3f), new Vector3(7.0f, -0.25f, 2.45f) };
            var padNorth = new List<Vector3> { new Vector3(6.4f, -0.25f, 6.55f), new Vector3(7.2f, -0.25f, 6.68f) };
            var padRes = new System.Text.StringBuilder(); bool padOk = true;
            bool nightRun = b.Variant == "night";
            var beside = new List<Vector3> { OnGround(b, 3.4f, 4.3f), OnGround(b, 9.4f, 4.3f) };
            foreach (var (name, from, side) in new[] { ("pad_south", new Vector3(6.4f, 1.4f, -0.6f), padSouth), ("pad_north", new Vector3(6.4f, 1.4f, 9.3f), padNorth) })
            {
                readings = new List<(string, List<Vector3>)> { ("top", padTop), ("near side", side), ("ground beside", beside) };
                yield return StartCoroutine(Picture(b, name, from, new Vector3(6.4f, -0.2f, 4.4f), 60f));
                readings = null;
                lastReadings.TryGetValue("top", out var top); lastReadings.TryGetValue("near side", out var sd); lastReadings.TryGetValue("ground beside", out var gr);
                padRes.Append($"{name}: top {top:F1}/255, near side {sd:F1}/255, ground beside {gr:F1}/255; ");
                // day: a sunlit concrete top (the 2.4 pad read 31-42); night (3.3: H3VR's own ambient, no moon, the pad far
                // outside the lamp's reach): as dark as the ground beside it, both at H3VR's near-black (within 3/255 of each
                // other), or, where the ground reads brighter, the top at least 70 % of it
                padOk &= nightRun ? (top >= 0 && gr >= 0 && (System.Math.Abs(top - gr) <= 3.0 || top >= 0.7 * gr)) : top > 60;
            }
            if (F45Graphics.CfgShadow.Value != shadowBefore) { F45Graphics.CfgShadow.Value = shadowBefore; yield return null; }
            Check(nightRun ? "clay-thrower pad top lit like the ground (night)" : "clay-thrower pad top lit by the sun", padOk,
                  padRes + (nightRun ? "(pass: within 3/255 of the ground beside the pad, or at least 70 % of it)" : "(pass: the top above 60/255; sun shadows off for these pictures)"));
        }

        static long SkyBytes(Cubemap c)
        {
            long n = 0;
            int bpp4 = c.format == TextureFormat.DXT1 ? 8 : 16;
            for (int m = 0; m < c.mipmapCount; m++) { int sz = System.Math.Max(1, c.width >> m); n += (long)((sz + 3) / 4) * ((sz + 3) / 4) * bpp4; }
            return n * 6;
        }

        static Vector3 TargetCenter(LevelBuilder b, Vector3 sp)
        {
            var t = Plugin.Scene.points.targets;
            if (t == null || t.Count == 0) return sp + new Vector3(0, 1.2f, 10f);
            var c = Vector3.zero;
            foreach (var x in t) c += Env.V3(x.pos);
            return c / t.Count;
        }

        static Vector3 SkyDir()
        {
            var s = RenderSettings.sun;
            if (s != null) return (-s.transform.forward + Vector3.up * 0.2f).normalized * 10f;
            return new Vector3(0, 0.6f, 1f).normalized * 10f;
        }

        IEnumerator Picture(LevelBuilder b, string name, Vector3 from, Vector3 to, float fov, int extraMask = 0, Transform follow = null)
        {
            const int W = 1600, H = 900;
            // 4.3: b may be null in the game's own levels (the SpawnR pictures): the player's head camera, the test's name
            var player = b == null && Singleton<Player>.I != null ? Singleton<Player>.I.Head : null;
            var head = b != null ? b.HeadCamera : player != null ? player.GetComponent<Camera>() : Camera.main;
            var rt = new RenderTexture(W, H, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB) { name = "F45 autotest " + name, antiAliasing = 2 };
            rt.Create();
            var go = new GameObject("F45 autotest camera");
            var cam = go.AddComponent<Camera>();
            cam.stereoTargetEye = StereoTargetEyeMask.None;
            cam.targetTexture = rt;
            cam.clearFlags = CameraClearFlags.Skybox;
            cam.cullingMask = (head != null ? head.cullingMask : ~0) | extraMask;      // extraMask: the hands' layers, for the grip pictures
            cam.nearClipPlane = 0.05f;
            cam.farClipPlane = pictureFar > 0f ? pictureFar : Plugin.CfgDrawDistance.Value;
            cam.fieldOfView = fov;
            cam.allowHDR = true;
            var data = go.AddComponent<UniversalAdditionalCameraData>();
            var hd = head != null ? head.GetComponent<UniversalAdditionalCameraData>() : null;
            data.renderPostProcessing = hd != null ? hd.renderPostProcessing : true;
            if (hd != null) data.volumeLayerMask = hd.volumeLayerMask;
            go.transform.position = from;
            go.transform.LookAt(to, Vector3.up);
            if (follow != null) go.transform.SetParent(follow, true);     // 3.4: moves with a held item (grip pictures)
            yield return new WaitForEndOfFrame();
            yield return new WaitForEndOfFrame();
            lastMean = -1;
            var prev = RenderTexture.active;
            var tex = new Texture2D(W, H, TextureFormat.RGBA32, false);
            try
            {
                RenderTexture.active = rt;
                tex.ReadPixels(new Rect(0, 0, W, H), 0, 0, false);
                tex.Apply(false);
                double sum = 0, sum2 = 0;
                var px = tex.GetPixels32();
                foreach (var q in px) { double l = (0.2126 * q.r + 0.7152 * q.g + 0.0722 * q.b) / 255.0; sum += l; sum2 += l * l; }
                lastStats = ImgStats(px);
                lastPixels = px; lastVP = cam.projectionMatrix * cam.worldToCameraMatrix; lastW = W; lastH = H;   // 3.1: probes
                double mean = sum / px.Length, std = System.Math.Sqrt(System.Math.Max(0, sum2 / px.Length - mean * mean));
                string path = Path.Combine(_out, $"F45_{(b != null ? b.Variant : _variant)}_{name}.png");
                File.WriteAllBytes(path, tex.EncodeToPNG());
                lastMean = mean;
                string extra = "";
                if (readings != null)
                    foreach (var (label, pts) in readings)
                    {
                        double ls = 0; int ln = 0, seen = 0;
                        foreach (var wp in pts)
                        {
                            var spt = cam.WorldToScreenPoint(wp);
                            if (spt.z <= 0 || spt.x < 0 || spt.y < 0 || spt.x >= W || spt.y >= H) continue;
                            seen++;
                            int cx = (int)spt.x, cy = (int)spt.y;
                            for (int yy = cy - 3; yy <= cy + 3; yy++)
                                for (int xx = cx - 3; xx <= cx + 3; xx++)
                                {
                                    if (xx < 0 || yy < 0 || xx >= W || yy >= H) continue;
                                    var q = px[yy * W + xx];
                                    ls += 0.2126 * q.r + 0.7152 * q.g + 0.0722 * q.b; ln++;
                                }
                        }
                        extra += ln > 0 ? $"; {label} {ls / ln:F1}/255 ({seen} of {pts.Count} points in view)" : $"; {label}: not in view";
                        lastReadings[label] = ln > 0 ? ls / ln : -1;
                    }
                Log($"picture {name} -> {path} (mean {mean:F4} = {mean * 255:F1}/255, contrast {std:F3}; from {from} to {to}{extra})");
            }
            catch (Exception ex) { Log($"picture {name} failed: {ex.Message}"); }
            finally
            {
                RenderTexture.active = prev;
                cam.targetTexture = null;
                Destroy(go); rt.Release(); Destroy(rt); Destroy(tex);
            }
        }

        void Summary()
        {
            Plugin.Log.LogMessage($"[F45] autotest: {pass} passed, {fail} failed");
            try { File.WriteAllLines(Path.Combine(_out, $"F45_{_variant}_autotest.txt"), lines); } catch (Exception) { }
            FlushLogs();
        }

        /// <summary>4.3: BepInEx's disk log writes on a timer (every 2 s by default), and a quit right after the last line
        /// can leave it unwritten: written out now, so the summary line is in LogOutput.log when the game ends</summary>
        static void FlushLogs()
        {
            try
            {
                foreach (var l in BepInEx.Logging.Logger.Listeners)
                    if (l is BepInEx.Logging.DiskLogListener d) d.LogWriter?.Flush();
            }
            catch (Exception) { }
        }
    }
}
