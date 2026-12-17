// Builds Friendly 45 inside the borrowed scene (Sandbox_IndoorRange) once it has loaded: strips the Indoor Range's own
// geometry, lights and fixtures, then creates the level from the cache, places the Vendo and the player, and sets the
// sky, fog and lighting. Everything it creates is in the scene (destroyed with it) or tracked and destroyed a few frames
// after the next scene has loaded. The game's global state (projectile bounds, render passes) goes back before the next
// scene; the borrowed scene's lighting is left to the next scene (src\Teardown.cs, 4.3).
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Footlong;
using Footlong.Content;
using Unity.AI.Navigation;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;
using Debug = UnityEngine.Debug;

namespace F45Redux
{
    public partial class LevelBuilder : MonoBehaviour
    {
        internal static LevelBuilder Current;
        internal static BuildStats Last;

        // the borrowed scene's root objects that are its own level content (deactivated, never destroyed)
        static readonly string[] StripRoots = { "Lighting", "Architecture", "Decoration", "PaperTargetGroup", "NavMesh", "_NavMesh",
                                                "Ground", "perf test sphere" };
        static readonly string[] StripPaths = { "Functional Items/GrinderTerminal Return to hub" };
        const string VendoPath = "Functional Items/VendoMK1";
        const int EnvironmentLayer = 3;     // H3VR2's "Environment" layer (TagManager), as the Indoor Range's walls use

        internal string Variant;
        internal int Mask;
        internal bool Built, Failed;
        internal string Failure;
        internal BuildStats Stats = new BuildStats();
        internal readonly List<UnityEngine.Object> Created = new List<UnityEngine.Object>();
        internal EnvironmentState EnvState = new EnvironmentState();
        internal Vector3 SpawnPos, VendoPos, KioskPos;
        internal Quaternion SpawnRot;
        internal GameObject Vendo;
        internal Material SkyMaterial;
        internal Cubemap SkyCube, ReflCube;
        internal float AppliedFogDensity = -1f;
        internal Color AppliedFogColor;
        internal Camera HeadCamera;
        internal NavMeshSurface Surface;
        internal ReflectionProbe Probe;
        internal readonly List<Light> SceneLights = new List<Light>();
        internal int MovedLights;
        internal bool NavMeshBuilt;
        internal readonly List<Collider> AllColliders = new List<Collider>();
        GameShaders.Held skyBundle;
        Texture2D[] textures;
        Material[] materials;
        Mesh[] meshes;
        readonly Dictionary<string, Rigidbody> bodies = new Dictionary<string, Rigidbody>();
        readonly Dictionary<string, Transform> bodyTransforms = new Dictionary<string, Transform>();
        readonly Dictionary<string, SurfaceMaterialDef> surfaceDefs = new Dictionary<string, SurfaceMaterialDef>();
        Transform root, staticRoot, colliderRoot, bodyRoot;
        Stopwatch slice;

        internal static void Begin(Plugin plugin, Scene scene, string variant)
        {
            var go = new GameObject("F45Redux (" + variant + ")");
            SceneManager.MoveGameObjectToScene(go, scene);
            var b = go.AddComponent<LevelBuilder>();
            b.Variant = variant;
            b.Mask = variant == "day" ? 1 : 2;
            Current = b;
            Last = b.Stats;
            b.Stats.Variant = variant;
            CacheFiles.BeginPreload(variant);       // no-op when the transition prefix already started it
            FLSceneManager.BeforeSceneExit += b.OnBeforeSceneExit;
            b.StartCoroutine(b.Build());
        }

        void OnBeforeSceneExit()
        {
            FLSceneManager.BeforeSceneExit -= OnBeforeSceneExit;
            RestoreProjectileBounds();
            ReleaseGraphics();
            RestoreLightingAtLeave();
            if (F45Teardown.DestroyMode == F45Teardown.DestroyAt.Leaving) DestroyAtLeaving();
        }

        /// <summary>4.3: the borrowed scene's lighting is left to the next scene (src\Teardown.cs), except with the
        /// developer build's leave switches</summary>
        void RestoreLightingAtLeave()
        {
            if (F45Teardown.RestoreMode == F45Teardown.Restore.Leave) EnvState.Restore(true);
            else if (F45Teardown.RestoreMode == F45Teardown.Restore.LeaveNoProbes) EnvState.Restore(false);
        }

        int destroyedAtLeaving;

        /// <summary>4.3, the "leaving" switch: the level goes dark first (nothing draws its assets any more), then its
        /// created assets and those of the flashlights' kit in this scene are destroyed</summary>
        void DestroyAtLeaving()
        {
            try { gameObject.SetActive(false); } catch (Exception) { }
            destroyedAtLeaving = F45Teardown.DestroyNow(Created);
            Created.Clear();
            var kit = F45LightKit.Current;
            if (kit != null && kit.gameObject.scene == gameObject.scene) kit.DestroyAssetsNow();
        }

        // 3.1: the shadow / AO passes and their textures, and the H3VR post-processing volume, exist only in the level
        void ReleaseGraphics()
        {
            try { F45Shading.LevelGone(this); } catch (Exception e) { Plugin.Log.LogWarning("[F45] shading release: " + e.Message); }
            try { F45PostFx.Remove("left the level"); } catch (Exception e) { Plugin.Log.LogWarning("[F45] post-processing release: " + e.Message); }
        }

        void OnDestroy()
        {
            if (KitMode)
            {
                // 4.2: the Thing Flinger's kit in one of the game's own sandbox levels: it changed nothing of the scene.
                // 4.3: its assets go as src\Teardown.cs says
                Stats.DestroyedAssets = Created.Count;
                if (Kit == this) Kit = null;
                F45Teardown.Dispose(Created, (n, when) => $"Thing Flinger: left the level; {n} created assets destroyed {when}");
                Created.Clear();
                return;
            }
            FLSceneManager.BeforeSceneExit -= OnBeforeSceneExit;
            RestoreProjectileBounds();
            ReleaseGraphics();
            RestoreLightingAtLeave();       // only when BeforeSceneExit never came (EnvState.Restored)
            Stats.DestroyedAssets = Created.Count + destroyedAtLeaving;
            if (Current == this) Current = null;
            CacheFiles.Release();
            // 4.3: the created assets go a few frames after the next scene has loaded, then the sky shader's bundle when it
            // is released at all (src\Teardown.cs)
            var env = EnvState;
            var sky = skyBundle;
            string variant = Variant;
            int early = destroyedAtLeaving;
            if (F45Teardown.KeepSkyBundle) GameShaders.KeepForSession(sky);
            F45Teardown.Dispose(Created, (n, when) =>
            {
                if (!F45Teardown.KeepSkyBundle) GameShaders.Release(sky);
                string light = !env.Saved ? "not saved"
                    : env.Restored ? "restored"
                    : F45Teardown.RestoreMode == F45Teardown.Restore.After ? env.RestoreProbesAfter()
                    : "left to the next scene";
                return $"{variant}: level unloaded; {n + early} created assets destroyed {(early > 0 ? "at leaving" : when)}, lighting {light}";
            });
            Created.Clear();
        }

        internal T TrackObject<T>(T o) where T : UnityEngine.Object => Track(o);
        /// <summary>4.1: RETUBED's Texture Quality group offset the level's world textures were made at (int.MinValue
        /// without the group), and which textures are world textures (F45Textures.WorldSet)</summary>
        internal int TexturesOffset = int.MinValue;
        internal bool[] WorldTextures;
        internal int WorldTextureCount, TextureRebuilds;
        internal string LastTextureRebuild = "none";
        internal int TextureCount => textures != null ? textures.Length : 0;
        float nextGroupCheck;

        /// <summary>4.1: RETUBED's Texture Quality changed while in the level (its group's offset): the level's textures
        /// are not readable, so Unity cannot re-upload them by itself; the world textures are made again from the cache
        /// (read from the cache folder again: the build's file buffers are released), each uploaded at the new limit,
        /// and every material the level made points at the new one; the old ones are destroyed. The protected textures
        /// (panel, particles, small, data) are left as they are. Checked twice a second.</summary>
        void Update()
        {
            if (!Built || TexturesOffset == int.MinValue || Time.realtimeSinceStartup < nextGroupCheck) return;
            nextGroupCheck = Time.realtimeSinceStartup + 0.5f;
            try
            {
                int now = F45Textures.Offset();
                if (now == int.MinValue || now == TexturesOffset) return;
                var sw = System.Diagnostics.Stopwatch.StartNew();
                int was = TexturesOffset, n = RebuildTextures(now);
                TextureRebuilds++;
                LastTextureRebuild = $"group offset {was} -> {now}: {n} world textures made again in {sw.ElapsedMilliseconds} ms";
                Plugin.Log.LogInfo($"[F45] {Variant}: RETUBED's Texture Quality changed ({LastTextureRebuild})");
            }
            catch (Exception e)
            {
                TexturesOffset = int.MinValue;      // not tried again in this level
                Plugin.Log.LogWarning("[F45] following RETUBED's Texture Quality in the level: " + e.Message);
            }
        }

        internal int RebuildTextures(int offset)
        {
            TexturesOffset = offset;
            if (textures == null || WorldTextures == null || Plugin.Scene?.textures == null) return 0;
            var swap = new Dictionary<Texture, Texture2D>();
            foreach (var t in Plugin.Scene.textures)
            {
                if (t.id < 0 || t.id >= textures.Length || textures[t.id] == null || t.id >= WorldTextures.Length || !WorldTextures[t.id]) continue;
                try
                {
                    var bytes = System.IO.File.ReadAllBytes(System.IO.Path.Combine(Plugin.CacheDir, t.file));
                    var nt = Track(Assets.Texture(bytes, "F45 " + t.name, true));
                    swap[textures[t.id]] = nt;
                    textures[t.id] = nt;
                }
                catch (Exception e) { Plugin.Log.LogWarning($"[F45] texture quality: {t.name}: {e.Message}"); }
            }
            foreach (var o in Created)
            {
                if (!(o is Material m) || m == null) continue;
                foreach (var id in m.GetTexturePropertyNameIDs())
                {
                    var cur = m.GetTexture(id);
                    if (cur != null && swap.TryGetValue(cur, out var nt)) m.SetTexture(id, nt);
                }
            }
            foreach (var old in swap.Keys) { Created.Remove(old); Destroy(old); }
            return swap.Count;
        }
        internal Texture2D TextureAt(int id) => textures != null && id >= 0 && id < textures.Length ? textures[id] : null;

        T Track<T>(T o) where T : UnityEngine.Object
        {
            if (o != null) Created.Add(o);
            return o;
        }

        // ------------------------------------------------------------------------------------------------ build
        IEnumerator Build()
        {
            var total = Stopwatch.StartNew();
            slice = Stopwatch.StartNew();
            var scene = gameObject.scene;
            root = transform;
            Hold();
            Exception err = null;
            // 1. the borrowed scene: strip it before its objects run Start()
            try { Strip(scene); SetupGameplay(); }
            catch (Exception e) { err = e; }
            if (err != null) { Fail("preparing the scene", err); yield break; }
            // 2. the cache files (read on a background thread since the level was picked)
            while (!CacheFiles.IsDone) { Hold(); yield return null; }
            if (CacheFiles.Error != null || CacheFiles.Files == null) { Fail("reading the cache", CacheFiles.Error ?? new IOException("no data")); yield break; }
            var files = CacheFiles.Files;
            Stats.CacheBytes = CacheFiles.BytesRead;
            Stats.CacheReadSeconds = CacheFiles.ReadSeconds;
            var data = Plugin.Scene;
            staticRoot = new GameObject("Static").transform; staticRoot.SetParent(root, false);
            colliderRoot = new GameObject("Colliders").transform; colliderRoot.SetParent(root, false);
            bodyRoot = new GameObject("Targets").transform; bodyRoot.SetParent(root, false);
            byte[] bin = files["meshes.bin"];
            meshes = new Mesh[data.meshes.Count];
            // 3. colliders first, so the player can stand on the level as soon as possible
            IEnumerator step = Colliders(data, bin);
            while (true)
            {
                try { if (!step.MoveNext()) break; }
                catch (Exception e) { err = e; break; }
                Hold(); yield return null;
            }
            if (err != null) { Fail("colliders", err); yield break; }
            try { PlacePlayer(data); } catch (Exception e) { Plugin.Log.LogError("[F45] placing the player: " + e); }
            // 4. textures, materials, renderers
            foreach (var s in new[] { Textures(data, files), MaterialsStep(data), Renderers(data, bin), Lods(data) })
            {
                step = s;
                while (true)
                {
                    try { if (!step.MoveNext()) break; }
                    catch (Exception e) { err = e; break; }
                    Hold(); yield return null;
                }
                if (err != null) { Fail("geometry", err); yield break; }
            }
            // 5. environment, targets, Vendo, ambience, nav mesh
            try { Environment(data, files); } catch (Exception e) { Plugin.Log.LogError("[F45] environment: " + e); Stats.Errors++; }
            Hold(); yield return null;
            try { ExtendProjectileBounds(data); } catch (Exception e) { Plugin.Log.LogError("[F45] projectile bounds: " + e); Stats.Errors++; }
            try { FxSetup(data, files, bin); } catch (Exception e) { Plugin.Log.LogError("[F45] effects and sounds: " + e); Stats.Errors++; }
            try { if (Plugin.CfgTargets.Value) Bodies(data, bin); } catch (Exception e) { Plugin.Log.LogError("[F45] steel targets: " + e); Stats.Errors++; }
            try { PlaceVendo(data); } catch (Exception e) { Plugin.Log.LogError("[F45] Vendo: " + e); Stats.Errors++; }
            try { Ambience(data, files); } catch (Exception e) { Plugin.Log.LogError("[F45] ambience: " + e); Stats.Errors++; }
            Hold(); yield return null;
            if (Plugin.CfgNavMesh.Value)
            {
                var sw = Stopwatch.StartNew();
                try { BuildNavMesh(); } catch (Exception e) { Plugin.Log.LogError("[F45] nav mesh: " + e); Stats.Errors++; }
                Stats.NavMeshSeconds = sw.Elapsed.TotalSeconds;
            }
            try { PlacePlayer(data); } catch (Exception e) { Plugin.Log.LogError("[F45] placing the player: " + e); }
            try { if (Plugin.CfgItems.Value) VaultItems.Spawn(this, data); } catch (Exception e) { Plugin.Log.LogError("[F45] vault items: " + e); Stats.Errors++; }
            CacheFiles.Release();
            Stats.BuildSeconds = total.Elapsed.TotalSeconds;
            Built = true;
            try { TagFoliage(); } catch (Exception e) { Plugin.Log.LogWarning("[F45] tagging the foliage: " + e.Message); }
            try { F45Graphics.Apply(this, Variant + " level built"); } catch (Exception e) { Plugin.Log.LogError("[F45] settings: " + e); }
            Plugin.Log.LogInfo($"[F45] {Variant}: built in {Stats.BuildSeconds:F1} s: {Stats.Renderers} renderers, " +
                               $"{Stats.Triangles:N0} triangles, {Stats.Materials} materials ({Stats.MaterialFallbacks} fallback), " +
                               $"{Stats.Textures} textures ({Stats.TextureBytes / 1048576} MB), {Stats.Colliders} colliders, " +
                               $"{Stats.Bodies} steel-target bodies, {Stats.Props} props ({Stats.Shards} shards), nav mesh {(NavMeshBuilt ? "built" : "not built")}, {Stats.Errors} error(s)");
            // 6. let the player see it: release the freeze and fade in
            for (int i = 0; i < 2; i++) { Hold(); yield return null; }
            ViewFade.FadeToColor(default(Color), 0.6f);
        }

        void Fail(string what, Exception e)
        {
            Failed = true;
            Failure = what + ": " + (e?.Message ?? "?");
            Plugin.Log.LogError($"[F45] {Variant}: building the level failed at {what}: {e}");
            Stats.Errors++;
            // never leave the player in a black void: send them back to the Hub
            ViewFade.FadeToColor(default(Color), 0.3f);
            try { FLSceneManager.SceneTransitionAsync(CommonSceneDefs.Hub, false, false); } catch (Exception) { }
        }

        // keep the view black and the player still while the level is being made
        void Hold()
        {
            if (slice != null) slice.Restart();
            ViewFade.FadeToColor(Color.black, 0f);
            var p = Singleton<Player>.I;
            if (p != null)
            {
                if (p.CharacterController != null) p.CharacterController.DisableAllPhysics.Set(1f);
                if (p.LocomotionController != null) p.LocomotionController.disableAllMovement.Set(1f);
            }
        }

        bool TimeUp => slice.ElapsedMilliseconds > 30;

        // ------------------------------------------------------------------------------------------------ strip
        void Strip(Scene scene)
        {
            var roots = scene.GetRootGameObjects();
            var byName = new Dictionary<string, GameObject>();
            foreach (var r in roots) if (!byName.ContainsKey(r.name)) byName[r.name] = r;
            foreach (var n in StripRoots)
            {
                if (byName.TryGetValue(n, out var go)) { if (go.activeSelf) { go.SetActive(false); Stats.Stripped.Add(n); } }
                else Stats.StripMissing.Add(n);
            }
            foreach (var p in StripPaths)
            {
                var t = Find(roots, p);
                if (t != null) { t.gameObject.SetActive(false); Stats.Stripped.Add(p); }
                else Stats.StripMissing.Add(p);
            }
            // anything else with a renderer at the top level that this list does not know: report it
            foreach (var r in roots)
            {
                if (r == gameObject || !r.activeSelf) continue;
                if (Array.IndexOf(StripRoots, r.name) >= 0) continue;
                if (r.name == "CoreSystems" || r.name == "Functional Items" || r.name == "_SceneSettings" || r.name == "[AreaController]" || r.name == "_SoundZones" || r.name == "Player") continue;   // the game moves the player rig to the top level at runtime
                if (r.GetComponentInChildren<Renderer>(false) != null || r.GetComponentInChildren<Collider>(false) != null)
                    Stats.UnknownRoots.Add(r.name);
            }
            if (Stats.StripMissing.Count > 0 || Stats.UnknownRoots.Count > 0)
                Plugin.Log.LogWarning($"[F45] the borrowed scene differs from what this plugin knows: missing [{string.Join(", ", Stats.StripMissing)}], unknown [{string.Join(", ", Stats.UnknownRoots)}]");
            Plugin.Verbose("stripped: " + string.Join(", ", Stats.Stripped));
        }

        internal static Transform Find(GameObject[] roots, string path)
        {
            var parts = path.Split('/');
            foreach (var r in roots)
            {
                if (r.name != parts[0]) continue;
                var t = r.transform;
                for (int i = 1; i < parts.Length && t != null; i++) t = t.Find(parts[i]);
                if (t != null) return t;
            }
            return null;
        }

        void SetupGameplay()
        {
            var def = Registration.Defs[Variant];
            var ss = SceneSettings.Current;
            if (ss != null && Plugin.CfgIsolateVault.Value) ss.SceneDef = def;      // game mode stays the Indoor Range's: Sandbox
            // outdoor sound: gunshot tails and reverb as the game's outdoor scenes; ambience per the config
            var szc = FindAnyObjectByType<SoundZoneController>();
            if (szc != null)
            {
                szc.DefaultTailClass = AudioTailClass.OutsideForest;
                szc.DefaultReverbClass = AudioReverbClass.Forest;
                bool own = Plugin.CfgAmbience.Value == "H3VR" && Plugin.Scene.ambience != null && !string.IsNullOrEmpty(Plugin.Scene.ambience.file);
                // H3VR's loop when it was extracted; otherwise the game's own forest ambience (unless turned off)
                szc.DefaultAmbianceClass = Plugin.CfgAmbience.Value == "Off" || own ? AudioAmbianceClass.None : AudioAmbianceClass.Forest1;
            }
            // the pause menu's "Return To Hub", as the game's outdoor sandbox scenes set it up (PauseMenuSceneOptions)
            if (FindAnyObjectByType<PauseMenuSceneOptions>() == null)
            {
                var pgo = new GameObject("PauseMenuSceneOptions");
                pgo.transform.SetParent(root, false);
                var o = pgo.AddComponent<PauseMenuSceneOptions>();
                o.useReturnToSceneButton = true;
                o.requireConfirmation = false;
                o.modalDesc = "";
                o.modalYes = "Yes";
                o.modalNo = "No";
                o.returnToScene = CommonSceneDefs.Hub;
                o.returnToButtonText = "Return To Hub";
                o.keepPlayerState = false;
                o.keepPlayerHealth = false;
                o.useSecondaryButton = false;
            }
            var head = Singleton<Player>.I != null ? Singleton<Player>.I.Head : null;
            HeadCamera = head != null ? head.GetComponent<Camera>() : Camera.main;
            if (HeadCamera != null) HeadCamera.farClipPlane = Plugin.CfgDrawDistance.Value;
        }

        // ------------------------------------------------------------------------------------------------ colliders
        SurfaceMaterialDef SurfaceDef(string name)
        {
            if (string.IsNullOrEmpty(name)) name = "Concrete_Solid";
            if (surfaceDefs.TryGetValue(name, out var d)) return d;
            d = null;
            foreach (var s in ContentLoadManager.GetAssetsOfType<SurfaceMaterialDef>())
                if (s != null && s.name == name) { d = s; break; }
            if (d == null && name != "Concrete_Solid")
            {
                Stats.SurfaceFallbacks++;
                d = SurfaceDef("Concrete_Solid");
            }
            surfaceDefs[name] = d;
            return d;
        }

        IEnumerator Colliders(SceneData data, byte[] bin)
        {
            foreach (var c in data.colliders)
            {
                if ((c.mask & Mask) == 0 || !string.IsNullOrEmpty(c.body_path)) continue;
                var go = new GameObject("C " + c.path);
                go.layer = EnvironmentLayer;
                go.transform.SetParent(colliderRoot, false);
                go.transform.SetPositionAndRotation(Env.V3(c.pos), Env.Q(c.rot));
                go.transform.localScale = Env.V3(c.scale);
                var col = AddCollider(go, c, bin);
                if (col == null) { Destroy(go); continue; }
                AllColliders.Add(col);
                Stats.CountCollider(c.type);
                var def = SurfaceDef(c.surface);
                if (def != null)
                {
                    var sm = go.AddComponent<SurfaceMaterial>();
                    sm.Def = def;
                    Stats.SurfacesAssigned++;
                }
                if (TimeUp) yield return null;
            }
        }

        Collider AddCollider(GameObject go, ColliderInfo c, byte[] bin)
        {
            switch (c.type)
            {
                case "box":
                    var b = go.AddComponent<BoxCollider>();
                    b.center = Env.V3(c.center); b.size = Env.V3(c.size);
                    return b;
                case "sphere":
                    var s = go.AddComponent<SphereCollider>();
                    s.center = Env.V3(c.center); s.radius = c.radius;
                    return s;
                case "capsule":
                    var k = go.AddComponent<CapsuleCollider>();
                    k.center = Env.V3(c.center); k.radius = c.radius; k.height = c.height; k.direction = c.direction;
                    return k;
                case "mesh":
                    if (c.mesh < 0 || c.mesh >= meshes.Length) return null;
                    if (meshes[c.mesh] == null) meshes[c.mesh] = Track(Assets.Mesh(bin, Plugin.Scene.meshes[c.mesh], true));
                    var m = go.AddComponent<MeshCollider>();
                    m.convex = c.convex;
                    m.sharedMesh = meshes[c.mesh];
                    return m;
            }
            return null;
        }

        // ------------------------------------------------------------------------------------------------ textures etc.
        Texture2D white, flatNormal;

        /// <summary>the texture table (filled by the caller), the world-texture set, and the two small textures every
        /// material may use</summary>
        void BasicTextures(SceneData data)
        {
            textures = new Texture2D[data.textures.Count];
            WorldTextures = F45Textures.WorldSet(data);
            WorldTextureCount = WorldTextures.Count(w => w);
            TexturesOffset = F45Textures.Offset();
            white = Track(new Texture2D(4, 4, TextureFormat.RGBA32, false) { name = "F45 white" });
            var px = new Color32[16];
            for (int i = 0; i < 16; i++) px[i] = new Color32(255, 255, 255, 255);
            white.SetPixels32(px); white.Apply(false, true);
            // a flat normal map in H3VR2's layout (y in RGB, x in alpha, 128 = 0; linear), see Materials.WithNormalMap
            flatNormal = Track(new Texture2D(4, 4, TextureFormat.RGBA32, false, true) { name = "F45 flat normal" });
            for (int i = 0; i < 16; i++) px[i] = new Color32(128, 128, 128, 128);
            flatNormal.SetPixels32(px); flatNormal.Apply(false, true);
        }

        IEnumerator Textures(SceneData data, Dictionary<string, byte[]> files)
        {
            BasicTextures(data);
            foreach (var t in data.textures)
            {
                try
                {
                    textures[t.id] = Track(Assets.Texture(files[t.file], "F45 " + t.name, t.id < WorldTextures.Length && WorldTextures[t.id]));
                    Stats.Textures++;
                    Stats.TextureBytes += t.bytes;
                }
                catch (Exception e)
                {
                    Stats.TextureFailures++;
                    Plugin.Log.LogWarning($"[F45] texture {t.id} {t.name}: {e.Message}");
                }
                if (TimeUp) yield return null;
            }
        }

        IEnumerator MaterialsStep(SceneData data)
        {
            Materials.Created = Materials.Fallbacks = Materials.Details = Materials.VertexTinted = Materials.FlatNormals = Materials.Upgraded = 0;
            materials = new Material[data.materials.Count];
            if (Materials.FootlongStandard() == null)
                throw new InvalidOperationException("the game's shader '" + Materials.ShaderName + "' is not loaded");
            int fb0 = Materials.Fallbacks;
            foreach (var m in data.materials)
            {
                materials[m.id] = Track(Materials.Make(m, textures, white, flatNormal));
                Stats.Materials++;
                if (TimeUp) yield return null;
            }
            Stats.MaterialFallbacks = Materials.Fallbacks - fb0;
        }

        IEnumerator Renderers(SceneData data, byte[] bin)
        {
            bool lod0Only = Plugin.CfgLodMode.Value == "Lod0";
            foreach (var r in data.renderers)
            {
                if ((r.mask & Mask) == 0 || r.space == "body") continue;
                if (lod0Only && r.lod != null && r.lod[1] > 0) continue;
                var go = new GameObject(r.name);
                go.layer = EnvironmentLayer;
                go.transform.SetParent(staticRoot, false);
                Mesh mesh;
                if (r.mesh >= 0)
                {
                    if (meshes[r.mesh] == null) meshes[r.mesh] = Track(Assets.Mesh(bin, data.meshes[r.mesh], false));
                    mesh = meshes[r.mesh];
                }
                else
                {
                    mesh = Primitive(r.primitive);
                    go.transform.SetPositionAndRotation(Env.V3(r.pos), Env.Q(r.rot));
                    go.transform.localScale = Env.V3(r.scale);
                }
                if (mesh == null) { Destroy(go); continue; }
                go.AddComponent<MeshFilter>().sharedMesh = mesh;
                var mr = go.AddComponent<MeshRenderer>();
                Setup(mr, r);
                rendererObjects[r.id] = mr;
                Stats.Renderers++;
                Stats.Triangles += r.tris;
                if (TimeUp) yield return null;
            }
        }

        readonly Dictionary<int, Renderer> rendererObjects = new Dictionary<int, Renderer>();
        readonly Dictionary<string, Mesh> primitives = new Dictionary<string, Mesh>();

        Mesh Primitive(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            if (primitives.TryGetValue(name, out var m)) return m;
            m = null;
            try { m = Resources.GetBuiltinResource<Mesh>(name + ".fbx"); } catch (Exception) { }
            if (m == null)
            {
                PrimitiveType pt;
                if (Enum.TryParse(name, out pt))
                {
                    var tmp = GameObject.CreatePrimitive(pt);
                    m = tmp.GetComponent<MeshFilter>().sharedMesh;
                    Destroy(tmp);
                }
            }
            primitives[name] = m;
            return m;
        }

        void Setup(MeshRenderer mr, RendInfo r)
        {
            var mats = new Material[System.Math.Max(1, r.mats.Length)];
            for (int i = 0; i < mats.Length; i++)
            {
                int id = i < r.mats.Length ? r.mats[i] : -1;
                mats[i] = id >= 0 && id < materials.Length && materials[id] != null ? materials[id] : FallbackMaterial();
            }
            mr.sharedMaterials = mats;
            mr.shadowCastingMode = ShadowCastingMode.Off;
            mr.receiveShadows = false;
            mr.lightProbeUsage = LightProbeUsage.BlendProbes;
            mr.reflectionProbeUsage = ReflectionProbeUsage.BlendProbesAndSkybox;
            mr.motionVectorGenerationMode = MotionVectorGenerationMode.Camera;
            mr.allowOcclusionWhenDynamic = true;
        }

        Material _fallback;

        Material FallbackMaterial()
        {
            if (_fallback == null)
            {
                _fallback = Track(Materials.Make(new MatInfo { name = "fallback", template = "PBR", color = new[] { 0.5f, 0.5f, 0.5f, 1f }, fallback = true },
                    textures ?? new Texture2D[0], white, flatNormal));
                Stats.MaterialFallbacks++;
            }
            return _fallback;
        }

        IEnumerator Lods(SceneData data)
        {
            if (Plugin.CfgLodMode.Value == "Lod0") yield break;
            float scale = Plugin.CfgLodScale.Value;
            foreach (var g in data.lodgroups)
            {
                if ((g.mask & Mask) == 0) continue;
                var go = new GameObject("LOD " + g.path);
                go.transform.SetParent(staticRoot, false);
                go.transform.SetPositionAndRotation(Env.V3(g.pos), Env.Q(g.rot));
                go.transform.localScale = Env.V3(g.scale);
                var lg = go.AddComponent<LODGroup>();
                var lods = new List<LOD>();
                foreach (var L in g.lods)
                {
                    var rs = new List<Renderer>();
                    foreach (var rid in L.renderers)
                        if (rendererObjects.TryGetValue(rid, out var rr)) rs.Add(rr);
                    lods.Add(new LOD(Mathf.Clamp01(L.h / scale), rs.ToArray()));
                }
                // LOD heights must decrease
                for (int i = 1; i < lods.Count; i++)
                    if (lods[i].screenRelativeTransitionHeight >= lods[i - 1].screenRelativeTransitionHeight)
                    {
                        var l = lods[i]; l.screenRelativeTransitionHeight = lods[i - 1].screenRelativeTransitionHeight * 0.999f; lods[i] = l;
                    }
                lg.localReferencePoint = Env.V3(g.@ref);
                lg.size = g.size;
                lg.SetLODs(lods.ToArray());
                lg.fadeMode = LODFadeMode.None;
                Stats.LodGroups++;
                if (TimeUp) yield return null;
            }
        }

        // ------------------------------------------------------------------------------------------------ environment
        void Environment(SceneData data, Dictionary<string, byte[]> files)
        {
            EnvState.Save();
            if (!data.environment.TryGetValue(Variant, out var env)) return;
            bool night = Variant == "night";
            // fog: a FogVolume over everything (FogManager applies it to RenderSettings every frame)
            if (env.fog != null && env.fog.on && env.fog.density > 0)
            {
                var fgo = new GameObject("F45 Fog");
                fgo.transform.SetParent(root, false);
                var vol = fgo.AddComponent<Footlong.Volume>();
                vol.shape = Footlong.Volume.Shape.Box;
                vol.boxBounds = new Bounds(Vector3.zero, new Vector3(20000f, 20000f, 20000f));
                var fv = fgo.AddComponent<FogVolume>();
                fv.source = FogVolume.Source.Custom;
                fv.customDensity = env.fog.density;
                fv.customColor = Env.Col(env.fog.color);
                fv.blendDistance = 0f;
                fv.strength = 1f;
                fv.Priority = 100;
                RenderSettings.fogMode = env.fog.mode == 1 ? FogMode.Linear : env.fog.mode == 2 ? FogMode.Exponential : FogMode.ExponentialSquared;
                AppliedFogDensity = env.fog.density;
                AppliedFogColor = fv.customColor;
            }
            // ambient: one spherical-harmonics probe for the whole level, also written into the scene's light probes
            SphericalHarmonicsL2 sh;
            // 3.1: trilight and flat ambient as Unity shades them (Env.TrilightAsUnity: a flat color c shades as c); the
            // ambient intensity H3VR stores (1.5) is Unity 5's skybox-only multiplier and does not apply to a gradient
            if (env.ambient.mode == 1)
            {
                sh = Env.TrilightAsUnity(Env.Col(env.ambient.sky).linear, Env.Col(env.ambient.equator).linear, Env.Col(env.ambient.ground).linear, Plugin.CfgAmbient.Value, out var f);
                Stats.AmbientScale = f;
            }
            else if (env.ambient.mode == 3)      // flat: one color from every direction
            {
                var c = Env.Col(env.ambient.sky).linear;
                sh = Env.TrilightAsUnity(c, c, c, Plugin.CfgAmbient.Value, out var f);
                Stats.AmbientScale = f;
            }
            else
                // skybox ambient (the night): H3VR's stored probe, already scaled by its ambient intensity (0.4) and in
                // Unity's own SH form, so x1 is what Unity 5.6 shaded with (3.3: 3.2's default x3 had no source)
                sh = Env.FromArray(env.ambient.probe, night ? Plugin.CfgNightAmbient.Value : Plugin.CfgAmbient.Value);
            RenderSettings.ambientMode = AmbientMode.Custom;
            RenderSettings.ambientProbe = sh;
            Stats.AmbientUp = Env.Eval(sh, Vector3.up);
            Stats.AmbientDown = Env.Eval(sh, Vector3.down);
            var lp = LightmapSettings.lightProbes;
            if (lp != null)
            {
                var arr = new SphericalHarmonicsL2[lp.count];
                for (int i = 0; i < arr.Length; i++) arr[i] = sh;
                lp.bakedProbes = arr;
                Stats.LightProbesOverwritten = arr.Length;
            }
            // sky
            if (env.skybox != null && !string.IsNullOrEmpty(env.skybox.file) && files.TryGetValue(env.skybox.file, out var skyBytes))
            {
                SkyCube = Track(Assets.Cubemap(skyBytes, "F45 sky " + Variant));
                var skyShader = GameShaders.SkyboxCubemap(out skyBundle);
                Stats.SkyShaderSource = skyShader != null ? GameShaders.LastSource : "not found";
                if (skyShader != null)
                {
                    SkyMaterial = Track(new Material(skyShader) { name = "F45 sky " + Variant });
                    SkyMaterial.SetTexture("_Tex", SkyCube);
                    SkyMaterial.SetFloat("_Rotation", env.skybox.rotation);
                    SkyMaterial.SetFloat("_Exposure", env.skybox.exposure);
                    SkyMaterial.SetColor("_Tint", Env.Col(env.skybox.tint));
                    RenderSettings.skybox = SkyMaterial;
                }
                else Plugin.Log.LogWarning("[F45] Skybox/Cubemap shader not found; the sky stays plain");
            }
            if (HeadCamera != null) HeadCamera.clearFlags = CameraClearFlags.Skybox;
            // reflections: H3VR's captured cubemap as the default reflection (the scene's own probes are stripped)
            if (env.reflection != null && !string.IsNullOrEmpty(env.reflection.file) && files.TryGetValue(env.reflection.file, out var rb))
            {
                ReflCube = Track(Assets.Cubemap(rb, "F45 reflection " + Variant));
                RenderSettings.defaultReflectionMode = DefaultReflectionMode.Custom;
                RenderSettings.customReflectionTexture = ReflCube;
                RenderSettings.reflectionIntensity = env.reflection.intensity > 0 ? env.reflection.intensity : 1f;
                // ...and as a reflection probe over the whole level: URP (Forward+) samples probes; the default
                // reflection set at runtime was not used (first run: metal targets rendered black, no reflections)
                var pgo = new GameObject("F45 Reflection");
                pgo.transform.SetParent(root, false);
                pgo.transform.position = Env.V3(data.points.spawn?.pos) + Vector3.up * 1.5f;
                var probe = pgo.AddComponent<ReflectionProbe>();
                probe.mode = ReflectionProbeMode.Custom;
                probe.customBakedTexture = ReflCube;
                probe.size = new Vector3(20000f, 20000f, 20000f);
                probe.boxProjection = false;
                probe.blendDistance = 0f;
                probe.importance = 1;
                probe.intensity = RenderSettings.reflectionIntensity;
                Probe = probe;
                var rpl = Singleton<ReflectionProbeLookup>.I;
                if (rpl != null) rpl.UpdateProbes();
            }
            // lights
            if (env.lights != null)
                foreach (var L in env.lights)
                {
                    var lgo = new GameObject("F45 " + L.name);
                    lgo.transform.SetParent(root, false);
                    lgo.transform.SetPositionAndRotation(Env.V3(L.pos), Env.Q(L.rot));
                    var light = lgo.AddComponent<Light>();
                    SceneLights.Add(light);
                    light.color = Env.Col(L.color);
                    light.shadows = LightShadows.None;
                    light.renderMode = LightRenderMode.ForcePixel;
                    if (L.type == "directional")
                    {
                        light.type = LightType.Directional;
                        light.intensity = L.intensity * Plugin.CfgSun.Value;
                        RenderSettings.sun = light;
                    }
                    else if (L.type == "spot")
                    {
                        light.type = LightType.Spot;
                        light.intensity = L.intensity;
                        light.range = L.range;
                        light.spotAngle = L.spotAngle;
                        light.innerSpotAngle = L.spotAngle * 0.6f;
                    }
                    else
                    {
                        light.type = LightType.Point;
                        light.intensity = L.intensity;
                        light.range = L.range;
                    }
                    if (L.type != "directional")
                    {
                        // 3.3: the Vendo's lamp (H3VR's only night light, AlloySphereLight over the item kiosk; the day scene
                        // has none). URP's own spot with H3VR's values; its falloff is URP's inverse square with a range
                        // window, within about 20 % of H3VR's (Alloy's) at the 2-4.5 m where it lights the ground (DESIGN.md
                        // 3.3). Auto render mode, as H3VR's light; the light layer data URP reads, made explicit.
                        light.renderMode = LightRenderMode.Auto;
                        try { var ad = light.GetUniversalAdditionalLightData(); if (ad != null) LampLayers = (uint)ad.renderingLayers; } catch (Exception) { }
                        if (VendoLamp == null) { VendoLamp = light; LampSource = L; MoveLampToVendo(); }
                    }
                    Stats.Lights++;
                }
            // the moon (3.3: off unless Lighting.NightMoon is above 0; H3VR has none): a dim cool directional light from high
            // behind the firing line (which faces +Z), 35 degrees up and 15 degrees to the side
            if (night && RenderSettings.sun == null && Plugin.CfgNightMoon.Value > 0f)
            {
                var mgo = new GameObject("F45 Moon");
                mgo.transform.SetParent(root, false);
                mgo.transform.rotation = Quaternion.Euler(MoonElevation, MoonYaw, 0f);
                var moon = mgo.AddComponent<Light>();
                moon.type = LightType.Directional;
                moon.color = MoonColor;
                moon.intensity = Plugin.CfgNightMoon.Value;
                moon.shadows = LightShadows.None;
                moon.renderMode = LightRenderMode.ForcePixel;
                RenderSettings.sun = moon;
                Moon = moon;
                Stats.Lights++;
            }
        }

        internal int FoliageRenderers;

        /// <summary>3.7: the level's foliage (every renderer with an alpha-tested material that is not one of the ground's
        /// blend layers: the trees' needle and leaf cards, the plants, grass) gets the foliage rendering layer bit, so the
        /// shading draws its mesh normals for the resolve (F45Normals.shader). URP's rendering layers (light layers) are off
        /// in the game, so the bit changes nothing else</summary>
        void TagFoliage()
        {
            FoliageRenderers = 0;
            foreach (var r in GetComponentsInChildren<Renderer>(true))
            {
                if (r == null || r is ParticleSystemRenderer) continue;
                bool fol = false;
                foreach (var m in r.sharedMaterials)
                    if (m != null && m.IsKeywordEnabled("_ALPHATEST_ON") && !m.name.Contains("_layer") && !m.name.Contains("_mix")) { fol = true; break; }
                if (!fol) continue;
                r.renderingLayerMask |= F45Shading.FoliageLayerBit;
                FoliageRenderers++;
            }
            Plugin.Log.LogInfo($"[F45] {FoliageRenderers} foliage renderer(s) tagged for the shading's foliage normals");
            int props = 0;
            foreach (var rb in GetComponentsInChildren<Rigidbody>(true)) if (rb != null) props += F45Shading.TagProps(rb.gameObject);
            Plugin.Log.LogInfo($"[F45] {props} prop renderer(s) tagged for the shading's prop normals");
        }

        internal const float MoonElevation = 35f, MoonYaw = 15f;
        internal static readonly Color MoonColor = new Color(0.55f, 0.65f, 0.9f, 1f);
        internal Light Moon;
        internal Light VendoLamp;            // 3.3: H3VR's night spot, in front of the Vendo (night only)
        internal Transform PlacedVendo;      // 3.8.7: the Vendo where the level put it
        bool lampMoved;
        /// <summary>3.8.14: where the lamp hangs and where it points, in the Vendo's own space (the self-test reads them).
        /// 4.2: forward 0.57 m, where the lamp has always ended up: from 3.8.14 to 4.1 MoveLampToVendo hung it 0.297 m in
        /// front, and PlaceVendo's older 3.3 step ("a light within the Vendo's footprint moves to its face plus 0.25 m")
        /// then pushed it straight forward to 0.57 m. The world position is unchanged; the lamp now skips that step.</summary>
        internal static readonly Vector3 LampFromVendo = new Vector3(0f, 1.863f, 0.57f), LampAimFromVendo = new Vector3(0f, -0.9387f, 0.3446f);
        /// <summary>3.8.14: H3VR's lamp hangs over its item kiosk and points out across the ground; the Vendo stands a
        /// little beside that spot here, so the light did not look as if the Vendo's screen cast it. The lamp now hangs
        /// on the Vendo's center line, 1.86 m up and 0.57 m in front of it, pointing down and a little forward (20
        /// degrees from straight down), with no lean to either side: placed by hand in the level and then centered.
        /// H3VR's type, range, cone, color, and brightness. Runs once, when both exist.</summary>
        void MoveLampToVendo()
        {
            if (lampMoved || VendoLamp == null || PlacedVendo == null) return;
            lampMoved = true;
            VendoLamp.transform.position = PlacedVendo.TransformPoint(LampFromVendo);
            VendoLamp.transform.rotation = Quaternion.LookRotation(PlacedVendo.TransformDirection(LampAimFromVendo), PlacedVendo.forward);
            var lo = PlacedVendo.InverseTransformPoint(VendoLamp.transform.position); var ld = PlacedVendo.InverseTransformDirection(VendoLamp.transform.forward);
            Plugin.Log.LogInfo($"[F45] night lamp: {VendoLamp.type}, range {VendoLamp.range:F1} m, spot angle {VendoLamp.spotAngle:F0}; from the Vendo: right {lo.x:F3}, up {lo.y:F3}, forward {lo.z:F3} m; pointing right {ld.x:F3}, up {ld.y:F3}, forward {ld.z:F3}");
        }
        internal LightData LampSource;       // its values as H3VR has them
        internal uint LampLayers;

        // ------------------------------------------------------------------------------------------------ player, Vendo
        void PlacePlayer(SceneData data)
        {
            var sp = data.points.spawn;
            if (sp == null) return;
            SpawnPos = Env.V3(sp.pos);
            var fwd = Env.V3(sp.forward); fwd.y = 0;
            if (fwd.sqrMagnitude < 1e-4f) fwd = Vector3.forward;
            SpawnRot = Quaternion.LookRotation(fwd.normalized, Vector3.up);
            // stand on the ground below the H3VR reset point
            Physics.SyncTransforms();
            if (Physics.Raycast(SpawnPos + Vector3.up * 3f, Vector3.down, out var hit, 20f, 1 << EnvironmentLayer, QueryTriggerInteraction.Ignore))
                SpawnPos = hit.point;
            var p = Singleton<Player>.I;
            if (p == null) return;
            p.SetResetPoint(SpawnPos, SpawnRot);
            p.Teleport(SpawnPos, fwd.normalized);
        }


        internal List<Bounds> TableBounds(SceneData data) => PropBounds(data, "_FoldingTable");

        /// <summary>world bounds of the vault props' colliders (all props, or one kind)</summary>
        internal List<Bounds> PropBounds(SceneData data, string only = null)
        {
            var list = new List<Bounds>();
            foreach (var b in data.bodies)
            {
                if (!b.prop || b.shardOf != null || (only != null && b.name != only) || (b.mask & Mask) == 0 || !bodyTransforms.TryGetValue(b.path, out var tt)) continue;
                bool any = false; var bb = new Bounds();
                foreach (var c in tt.GetComponentsInChildren<Collider>(false))
                {
                    if (!any) { bb = c.bounds; any = true; } else bb.Encapsulate(c.bounds);
                }
                if (any) list.Add(bb);
            }
            return list;
        }

        internal static Bounds ColliderBounds(GameObject go)
        {
            bool any = false; var vb = new Bounds(go.transform.position, Vector3.zero);
            foreach (var c in go.GetComponentsInChildren<Collider>(false))
            {
                if (c.isTrigger) continue;
                if (!any) { vb = c.bounds; any = true; } else vb.Encapsulate(c.bounds);
            }
            return vb;
        }

        internal const float VendoMargin = 0.45f, ForwardCone = 60f;
        internal string VendoPlacement = "";

        /// <summary>The Vendo is bigger than H3VR's kiosk. Keep it beside the spawn, out of the forward view (more than
        /// ForwardCone from downrange), clear of every prop with walking room, on the ground, facing the spawn. Candidates
        /// start at the kiosk spot and step backward along the kiosk's facing (away from the range), then sideways.</summary>
        /// <summary>height of the level's own ground colliders below p (the Vendo and props are ignored)</summary>
        /// <summary>3.1 self-test: is this collider one of the level's own (not a prop, item, or the Vendo)</summary>
        internal bool IsLevelCollider(Collider c) => c != null && colliderRoot != null && c.transform.IsChildOf(colliderRoot);

        /// <summary>3.1 self-test: the level's ground height below p (the level's own colliders only)</summary>
        internal bool GroundBelow(Vector3 p, out float y)
        {
            y = p.y;
            float best = float.NegativeInfinity;
            foreach (var h in Physics.RaycastAll(new Vector3(p.x, p.y + 5f, p.z), Vector3.down, 20f, ~0, QueryTriggerInteraction.Ignore))
                if (IsLevelCollider(h.collider) && h.point.y > best) best = h.point.y;
            if (float.IsNegativeInfinity(best)) return false;
            y = best;
            return true;
        }

        /// <summary>3.1 self-test: one of the level's opaque materials (Footlong Standard), for test objects</summary>
        internal Material OpaqueMaterial()
        {
            if (materials == null) return null;
            foreach (var m in materials)
                if (m != null && m.renderQueue <= 2000 && m.shader != null && m.shader.name.Contains("Footlong")) return m;
            return null;
        }

        bool LevelGround(Vector3 p, Transform vendo, out float y)
        {
            y = p.y;
            float best = float.NegativeInfinity;
            foreach (var h in Physics.RaycastAll(new Vector3(p.x, p.y + 5f, p.z), Vector3.down, 20f, ~0, QueryTriggerInteraction.Ignore))
            {
                if (h.collider == null || h.collider.transform.IsChildOf(vendo) || colliderRoot == null || !h.collider.transform.IsChildOf(colliderRoot)) continue;
                if (h.point.y > best) best = h.point.y;
            }
            if (float.IsNegativeInfinity(best)) return false;
            y = best;
            return true;
        }

        void PlaceVendoClear(SceneData data, Transform vendo, Vector3 kioskFwd)
        {
            Physics.SyncTransforms();
            var props = PropBounds(data);
            var sp = Env.V3(data.points.spawn?.pos);
            var down = Env.V3(data.points.spawn?.forward); down.y = 0; if (down.sqrMagnitude < 1e-4f) down = Vector3.forward; down.Normalize();
            var start = vendo.position;
            var side = Vector3.Cross(Vector3.up, kioskFwd).normalized;
            var tries = new List<Vector3>();
            for (int i = 0; i <= 10; i++) tries.Add(start - kioskFwd * (0.15f * i));
            // then a ring around the spawn, outside the forward cone, nearest to the kiosk spot first
            var ring = new List<Vector3>();
            foreach (float r in new[] { 1.8f, 2.4f, 3.0f, 4.0f, 5.0f, 6.5f })
                for (int a = 70; a <= 180; a += 10)
                    foreach (int sgn in new[] { 1, -1 })
                        ring.Add(sp + Quaternion.Euler(0, sgn * a, 0) * down * r);
            ring.Sort((x, y) => Vector3.Distance(x, start).CompareTo(Vector3.Distance(y, start)));
            tries.AddRange(ring);
            foreach (float maxDist in new[] { 3.5f, 5f, 7f })
            foreach (var cand in tries)
            {
                var p = cand;
                if (!LevelGround(p, vendo, out var gy)) { Plugin.Log.LogInfo($"[F45] Vendo candidate {p}: rejected, no level ground below"); continue; }
                p.y = gy;
                var toSpawn = sp - p; toSpawn.y = 0;
                var rot = Quaternion.LookRotation(toSpawn.sqrMagnitude > 1e-4f ? toSpawn.normalized : kioskFwd, Vector3.up);
                vendo.SetPositionAndRotation(p, rot);
                Physics.SyncTransforms();
                var vb = ColliderBounds(vendo.gameObject);
                bool clear = true;
                foreach (var pb in props)
                {
                    var g = pb; g.Expand(new Vector3(VendoMargin * 2, 0, VendoMargin * 2));
                    if (g.Intersects(vb)) { clear = false; break; }
                }
                var dir = p - sp; dir.y = 0;
                float ang = Vector3.Angle(down, dir);
                if (!(clear && ang > ForwardCone && dir.magnitude < maxDist))
                {
                    Plugin.Log.LogInfo($"[F45] Vendo candidate {p}: rejected ({(clear ? "" : "too close to a prop; ")}{(ang > ForwardCone ? "" : $"{ang:F0} degrees from downrange; ")}{(dir.magnitude < maxDist ? "" : $"{dir.magnitude:F1} m from the spawn")})");
                    continue;
                }
                {
                    var rb = vendo.GetComponent<Rigidbody>();
                    if (rb != null) { rb.position = p; rb.rotation = rot; }
                    VendoPlacement = $"{Vector3.Distance(p, start):F2} m from the kiosk spot, {dir.magnitude:F1} m from the spawn at {ang:F0} degrees from downrange, facing the spawn";
                    Plugin.Log.LogInfo("[F45] Vendo placed " + VendoPlacement);
                    PlacedVendo = vendo; MoveLampToVendo();
                    return;
                }
            }
            vendo.position = start;
            PlacedVendo = vendo; MoveLampToVendo();
            VendoPlacement = "no clear spot found; left at the kiosk spot";
            Plugin.Log.LogWarning("[F45] Vendo: " + VendoPlacement);
        }

        void PlaceVendo(SceneData data)
        {
            var roots = gameObject.scene.GetRootGameObjects();
            var t = Find(roots, VendoPath);
            if (t == null)
            {
                var v = FindAnyObjectByType<Footlong.Vendo>();
                t = v != null ? v.transform : null;
            }
            if (t == null) { Plugin.Log.LogWarning("[F45] no Vendo in the borrowed scene"); return; }
            var k = data.points.kiosk;
            if (k == null) return;
            KioskPos = Env.V3(k.pos);
            // H3VR's kiosk faces +X toward the shooting bench; the Vendo's front (VendOS screen, tray) is its local +Z
            var fwd = Env.V3(k.forward); fwd.y = 0;
            if (fwd.sqrMagnitude < 1e-4f) fwd = Vector3.right;
            fwd.Normalize();
            var pos = KioskPos;
            if (k.bounds != null)
                pos = new Vector3((k.bounds[0] + k.bounds[3]) * 0.5f, k.bounds[1], (k.bounds[2] + k.bounds[5]) * 0.5f);
            // its back where the kiosk's panel stood: center the Vendo's 0.6 m depth on the panel line
            pos = new Vector3(KioskPos.x, pos.y, KioskPos.z);
            Physics.SyncTransforms();
            if (LevelGround(new Vector3(pos.x, KioskPos.y, pos.z), t, out var gy0))
                pos.y = gy0;
            var rot = Quaternion.LookRotation(fwd, Vector3.up);
            t.SetPositionAndRotation(pos, rot);
            var rb = t.GetComponent<Rigidbody>();
            if (rb != null) { rb.position = pos; rb.rotation = rot; }
            Vendo = t.gameObject;
            // the Vendo is bigger than H3VR's kiosk: slide it sideways (its facing kept) until H3VR's folding tables and
            // what lies on them are clear, with walking room
            try { PlaceVendoClear(data, t, fwd); pos = t.position; fwd = t.forward; fwd.y = 0; fwd.Normalize(); } catch (Exception e) { Plugin.Log.LogWarning("[F45] Vendo clearance: " + e.Message); }
            // H3VR's night light hung over its item kiosk (2.2 m up, 0.8 m behind the kiosk's front, aimed forward and
            // down at the table). The Vendo is deeper than the kiosk and would hide it: move such a light to just in
            // front of the Vendo's face, keeping its height, aim, range, and color.
            foreach (var l in SceneLights)
            {
                if (l == null || l.type == LightType.Directional) continue;
                if (l == VendoLamp && lampMoved) continue;      // 4.2: already hung at its place on the Vendo (LampFromVendo)
                var d = l.transform.position - pos;
                float along = Vector3.Dot(new Vector3(d.x, 0, d.z), fwd);
                float lateral = (new Vector3(d.x, 0, d.z) - fwd * along).magnitude;
                const float front = 0.32f + 0.25f;    // the Vendo's face (local z 0.32) plus a margin
                if (lateral < 1.2f && along < front && along > -1.5f)
                {
                    l.transform.position += fwd * (front - along);
                    MovedLights++;
                }
            }
            VendoPos = pos;
            Physics.SyncTransforms();
        }

        // ------------------------------------------------------------------------------------------------ steel targets
        /// <summary>the bodies of one build: the level's own (fields below), or one copy of a prop (the clay thrower's
        /// thrown objects, src/Flinger.cs), built by the same code</summary>
        internal sealed class BodySet
        {
            internal Dictionary<string, Rigidbody> Bodies = new Dictionary<string, Rigidbody>();
            internal Dictionary<string, Transform> Transforms = new Dictionary<string, Transform>();
            internal Dictionary<string, List<(string node, GameObject go, Collider col)>> Nodes = new Dictionary<string, List<(string, GameObject, Collider)>>();
            internal List<F45Shatter> Shatters = new List<F45Shatter>();
            internal List<F45SodaCan> SodaCans = new List<F45SodaCan>();
            internal List<F45Steel> Steels = new List<F45Steel>();
            internal List<F45Grabbable> Grabbables = new List<F45Grabbable>();
            internal bool Level;                  // the level's own set: counts into Stats, colliders into AllColliders
            internal bool Unlocked;               // a thrown copy: H3VR's ThingFlinger unlocks its kinematic lock
        }

        BodySet levelSet;
        readonly Dictionary<string, List<RendInfo>> rendByBody = new Dictionary<string, List<RendInfo>>();
        readonly Dictionary<string, List<ColliderInfo>> collByBody = new Dictionary<string, List<ColliderInfo>>();

        void IndexBodyParts(SceneData data)
        {
            rendByBody.Clear(); collByBody.Clear();
            foreach (var r in data.renderers)
            {
                if ((r.mask & Mask) == 0 || r.space != "body" || r.body_path == null) continue;
                if (!rendByBody.TryGetValue(r.body_path, out var l)) rendByBody[r.body_path] = l = new List<RendInfo>();
                l.Add(r);
            }
            foreach (var c in data.colliders)
            {
                if ((c.mask & Mask) == 0 || c.body_path == null) continue;
                if (!collByBody.TryGetValue(c.body_path, out var l)) collByBody[c.body_path] = l = new List<ColliderInfo>();
                l.Add(c);
            }
        }

        void Bodies(SceneData data, byte[] bin)
        {
            IndexBodyParts(data);
            levelSet = new BodySet
            {
                Bodies = bodies, Transforms = bodyTransforms, Nodes = NodeObjects, Shatters = Shatters, SodaCans = SodaCans,
                Steels = Steels, Grabbables = Grabbables, Level = true,
            };
            Shatters.Clear(); SodaCans.Clear(); Steels.Clear(); Grabbables.Clear();
            var list = data.bodies.Where(b => (b.mask & Mask) != 0).ToList();
            BuildSet(levelSet, list, null, bodyRoot, bin, () =>
            {
                try { BuildBin(data); } catch (Exception e) { Plugin.Log.LogError("[F45] trash bin: " + e); Stats.Errors++; }
            });
            foreach (var kv in bodies) BodiesByPath[kv.Key] = kv.Value;
            foreach (var kv in bodyTransforms) BodyTransforms[kv.Key] = kv.Value;
            Stats.Shatterables = Shatters.Count;
            Stats.SodaCans = SodaCans.Count;
            Stats.Grabbables = Grabbables.Count;
            try { F45Grips.Setup(this, data, bin); } catch (Exception e) { Plugin.Log.LogError("[F45] grips: " + e); Stats.Errors++; }
            try { BuildFlinger(data); } catch (Exception e) { Plugin.Log.LogError("[F45] clay thrower: " + e); Stats.Errors++; }
        }

        /// <summary>bodies (with their renderers, colliders, rigidbodies), then H3VR's breakables and grabbing for them,
        /// shards switched off, joints. `pose` moves a body (null: where the cache has it).</summary>
        void BuildSet(BodySet s, List<BodyInfo> list, Func<BodyInfo, (Vector3 pos, Quaternion rot)> pose, Transform parent, byte[] bin, Action beforeShardsOff = null)
        {
            var data = Plugin.Scene;
            foreach (var b in list)
            {
                var go = new GameObject(b.name);
                go.layer = 0;
                go.transform.SetParent(parent, false);
                if (pose == null) go.transform.SetPositionAndRotation(Env.V3(b.pos), Env.Q(b.rot));
                else { var (p, q) = pose(b); go.transform.SetPositionAndRotation(p, q); }
                go.transform.localScale = Env.V3(b.scale);
                s.Transforms[b.path] = go.transform;
                if (b.prop && b.shardOf == null)
                {
                    var pi = data.props?.FirstOrDefault(x => x.path == b.path);
                    var mark = go.AddComponent<F45Prop>();
                    mark.Path = b.path; mark.Id = pi?.id ?? b.name; mark.DisplayName = pi?.displayName ?? mark.Id;
                }
            }
            foreach (var b in list)
            {
                if (!s.Transforms.TryGetValue(b.path, out var bt)) continue;
                if (rendByBody.TryGetValue(b.path, out var rl))
                    foreach (var r in rl)
                    {
                        var go = new GameObject(r.name);
                        go.transform.SetParent(bt, false);
                        Mesh mesh;
                        if (r.mesh >= 0)
                        {
                            if (meshes[r.mesh] == null && bin != null) meshes[r.mesh] = Track(Assets.Mesh(bin, data.meshes[r.mesh], false));
                            mesh = meshes[r.mesh];      // already in the body's local space (the extractor applied inverse(body) * world)
                        }
                        else
                        {
                            mesh = Primitive(r.primitive);
                            go.transform.localPosition = Env.V3(r.pos);
                            go.transform.localRotation = Env.Q(r.rot);
                            go.transform.localScale = Env.V3(r.scale);
                        }
                        if (mesh == null) { Destroy(go); continue; }
                        go.AddComponent<MeshFilter>().sharedMesh = mesh;
                        var mr = go.AddComponent<MeshRenderer>();
                        Setup(mr, r);
                        if (s.Level) { Stats.Renderers++; Stats.Triangles += r.tris; }
                        Node(s, r.body_path, r.node, go, null);
                        if (r.hidden) go.SetActive(false);       // the soda can's other states
                    }
                if (collByBody.TryGetValue(b.path, out var cl))
                    foreach (var c in cl)
                    {
                        var go = new GameObject("C " + c.path);
                        go.layer = bt.gameObject.layer;
                        go.transform.SetParent(bt, false);
                        // collider transforms are relative to the body (inverse(body) * world, decomposed)
                        go.transform.localPosition = Env.V3(c.pos);
                        go.transform.localRotation = Env.Q(c.rot);
                        go.transform.localScale = Env.V3(c.scale);
                        if (c.type == "mesh" && (c.mesh < 0 || c.mesh >= meshes.Length || (meshes[c.mesh] == null && bin == null))) { Destroy(go); continue; }
                        var col = AddCollider(go, c, bin);
                        if (col == null) { Destroy(go); continue; }
                        if (s.Level) { AllColliders.Add(col); Stats.CountCollider(c.type); }
                        var def = SurfaceDef(c.surface);
                        if (def != null) { var sm = go.AddComponent<SurfaceMaterial>(); sm.Def = def; if (s.Level) Stats.SurfacesAssigned++; }
                        Node(s, c.body_path, c.node, go, col);
                    }
            }
            foreach (var b in list)
            {
                if (!s.Transforms.TryGetValue(b.path, out var t)) continue;
                var rb = t.gameObject.AddComponent<Rigidbody>();
                rb.mass = b.mass;
                rb.linearDamping = b.drag;
                rb.angularDamping = b.angularDrag;
                rb.useGravity = b.gravity;
                rb.interpolation = RigidbodyInterpolation.Interpolate;
                rb.collisionDetectionMode = CollisionDetectionMode.Discrete;
                rb.constraints = (RigidbodyConstraints)b.constraints;
                rb.isKinematic = b.kinematic && !s.Unlocked;
                s.Bodies[b.path] = rb;
                if (s.Level)
                {
                    if (b.prop) { if (b.shardOf == null) Stats.Props++; else Stats.Shards++; }
                    else Stats.Bodies++;
                }
            }
            // vault props: H3VR's breakables, grabbing, and the trash bin (src/Breakables.cs, Grab.cs, Bin.cs)
            try { BuildBreakables(s); } catch (Exception e) { Plugin.Log.LogError("[F45] breakables: " + e); if (s.Level) Stats.Errors++; }
            try { BuildGrabbing(s, list); } catch (Exception e) { Plugin.Log.LogError("[F45] grabbing: " + e); if (s.Level) Stats.Errors++; }
            beforeShardsOff?.Invoke();
            // shards wait switched off (as in H3VR's prefabs) inside the object they come from, and follow it
            foreach (var b in list)
                if (b.shardOf != null && s.Transforms.TryGetValue(b.path, out var st)) st.gameObject.SetActive(false);
            foreach (var b in list)
            {
                if (!s.Bodies.TryGetValue(b.path, out var rb) || b.joints == null) continue;
                foreach (var j in b.joints) Joint(s, rb, j);
            }
        }

        // ------------------------------------------------------------------------------------------------ prop nodes
        // every prop renderer and collider remembers its H3VR prefab node (path), so H3VR's Core objects, colliders,
        // and display states can be found again
        internal readonly Dictionary<string, List<(string node, GameObject go, Collider col)>> NodeObjects = new Dictionary<string, List<(string, GameObject, Collider)>>();
        internal readonly List<F45Shatter> Shatters = new List<F45Shatter>();
        internal readonly List<F45SodaCan> SodaCans = new List<F45SodaCan>();
        internal readonly List<F45Steel> Steels = new List<F45Steel>();
        internal readonly Dictionary<string, Rigidbody> BodiesByPath = new Dictionary<string, Rigidbody>();
        internal readonly Dictionary<string, Transform> BodyTransforms = new Dictionary<string, Transform>();
        internal Transform BodyRoot => bodyRoot;

        static void Node(BodySet s, string body, string node, GameObject go, Collider col)
        {
            if (string.IsNullOrEmpty(body) || node == null) return;
            if (!s.Nodes.TryGetValue(body, out var l)) s.Nodes[body] = l = new List<(string, GameObject, Collider)>();
            l.Add((node, go, col));
        }

        static bool Under(string node, string top) => top != null && (top.Length == 0 || node == top || node.StartsWith(top + "/", StringComparison.Ordinal));

        static Transform PoseChild(Transform parent, string name, float[] pose)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            if (pose != null && pose.Length >= 7)
            {
                go.transform.localPosition = new Vector3(pose[0], pose[1], pose[2]);
                go.transform.localRotation = new Quaternion(pose[3], pose[4], pose[5], pose[6]);
            }
            return go.transform;
        }

        void FxSetup(SceneData data, Dictionary<string, byte[]> files, byte[] bin)
        {
            F45Fx.Reset();
            F45Fx.LevelMaterials = materials;
            F45Fx.Textures = textures;
            F45Fx.Track = o => Track(o);
            var fxRoot = new GameObject("Effects");
            fxRoot.transform.SetParent(root, false);
            F45Fx.Root = fxRoot.transform;
            // the chips' meshes now (the mesh blob is released when the build ends)
            // (readable: a ParticleSystemRenderer in mesh mode reads the mesh on the CPU; 2.7.1's log: "No mesh data
            // available ... Read/Write Enabled", so the wood and clay chips were never drawn)
            var fxMeshes = new Dictionary<int, Mesh>();
            foreach (var f in data.breakables?.fx ?? new List<FxInfo>())
                foreach (var sy in f.systems)
                    foreach (var id in sy.renderer?.meshes ?? new int[0])
                        if (id >= 0 && id < data.meshes.Count && !fxMeshes.ContainsKey(id)) fxMeshes[id] = Track(Assets.Mesh(bin, data.meshes[id], true));
            F45Fx.MeshOf = id => fxMeshes.TryGetValue(id, out var m) ? m : null;
            F45Sfx.Load(data.breakables, files, o => Track(o));
            Stats.SoundClips = F45Sfx.Clips != null ? F45Sfx.Clips.Count(c => c != null) : 0;
        }

        void BuildBreakables(BodySet s)
        {
            var bk = Plugin.Scene.breakables;
            var bodies = s.Bodies; var bodyTransforms = s.Transforms; var NodeObjects = s.Nodes;
            var Shatters = s.Shatters; var SodaCans = s.SodaCans; var Steels = s.Steels;
            if (bk == null) return;
            var byIndex = new Dictionary<int, F45Shatter>();
            int first = Shatters.Count;
            foreach (var e in bk.shatter ?? new List<ShatterInfo>())
            {
                if (!bodyTransforms.TryGetValue(e.body, out var t)) continue;
                var sh = t.gameObject.AddComponent<F45Shatter>();
                sh.Info = e;
                sh.Init();
                sh.RB = e.ownsBody && bodies.TryGetValue(e.body, out var rb) ? rb : null;
                sh.Self = PoseChild(t, "node " + e.node, e.pose);
                foreach (var sp in e.spawn ?? new List<SpawnInfo>()) sh.SpawnPoints.Add(PoseChild(t, "fx point " + sp.point, sp.pose));
                if (NodeObjects.TryGetValue(e.body, out var objs))
                    foreach (var (node, go, col) in objs)
                    {
                        if (e.core != null && Under(node, e.core)) sh.Core.Add(go);
                        if (col != null && e.collider != null && node == e.collider) sh.C.Add(col);
                    }
                foreach (var sp in e.shards ?? new List<string>())
                    if (bodyTransforms.TryGetValue(sp, out var st)) { st.SetParent(t, true); sh.Shards.Add(st.gameObject); }
                byIndex[e.index] = sh;
                Shatters.Add(sh);
            }
            var built = Shatters.Skip(first).ToList();
            foreach (var sh in built)
                foreach (var i in sh.Info.passthrough ?? new int[0])
                    if (byIndex.TryGetValue(i, out var o)) sh.PassThrough.Add(o);
            // which H3VR script receives a collider's hits and collisions: the deepest UberShatterable above it in the
            // prefab (the pot's root script for all its colliders; a standee part's own script for its part)
            var byBody = new Dictionary<string, List<F45Shatter>>();
            foreach (var sh in built)
            {
                if (!byBody.TryGetValue(sh.Info.body, out var l)) byBody[sh.Info.body] = l = new List<F45Shatter>();
                l.Add(sh);
            }
            foreach (var kv in byBody)
            {
                if (!NodeObjects.TryGetValue(kv.Key, out var objs) || !bodyTransforms.TryGetValue(kv.Key, out var t)) continue;
                var router = t.gameObject.AddComponent<F45CollisionRouter>();
                foreach (var (node, go, col) in objs)
                {
                    if (col == null) continue;
                    F45Shatter best = null;
                    foreach (var sh in kv.Value)
                        if (Under(node, sh.Info.node) && (best == null || sh.Info.node.Length > best.Info.node.Length)) best = sh;
                    if (best == null) continue;
                    router.ByCollider[col] = best;
                    var relay = go.GetComponent<F45HitRelay>() ?? go.AddComponent<F45HitRelay>();
                    relay.Shatter = best;
                }
            }
            foreach (var so in bk.soda ?? new List<SodaInfo>())
            {
                if (!bodyTransforms.TryGetValue(so.body, out var t)) continue;
                var can = t.gameObject.AddComponent<F45SodaCan>();
                can.Info = so;
                can.RB = bodies.TryGetValue(so.body, out var rb) ? rb : null;
                if (NodeObjects.TryGetValue(so.body, out var objs))
                {
                    foreach (var kv in so.nodes)
                        foreach (var (node, go, col) in objs)
                            if (kv.Value != null && node == kv.Value && col == null) can.Display[kv.Key] = go;
                    foreach (var (node, go, col) in objs)
                        if (col != null) { var relay = go.GetComponent<F45HitRelay>() ?? go.AddComponent<F45HitRelay>(); relay.Soda = can; }
                }
                can.Setup();
                SodaCans.Add(can);
            }
            foreach (var si in bk.steel ?? new List<SteelInfo>())
            {
                if (!bodyTransforms.TryGetValue(si.body, out var t) || !bodies.TryGetValue(si.body, out var srb)) continue;
                var steel = t.gameObject.AddComponent<F45Steel>();
                steel.Info = si;
                foreach (var col in t.GetComponentsInChildren<Collider>(true))
                {
                    if (col.isTrigger || col.attachedRigidbody != srb) continue;
                    var relay = col.GetComponent<F45HitRelay>() ?? col.gameObject.AddComponent<F45HitRelay>();
                    relay.Steel = steel;
                }
                Steels.Add(steel);
            }
        }

        void Joint(BodySet s, Rigidbody rb, JointInfo j)
        {
            if (j.type != "CharacterJoint") { Plugin.Verbose("joint type " + j.type + " not rebuilt"); return; }
            var cj = rb.gameObject.AddComponent<CharacterJoint>();
            cj.autoConfigureConnectedAnchor = false;
            cj.anchor = Env.V3(j.anchor);
            cj.axis = Env.V3(j.axis);
            if (j.swingAxis != null) cj.swingAxis = Env.V3(j.swingAxis);
            if (!string.IsNullOrEmpty(j.connected) && s.Bodies.TryGetValue(j.connected, out var other))
            {
                cj.connectedBody = other;
                if (j.autoConnected)
                {
                    // Unity computes it: the anchor in the other body's frame
                    var w = rb.transform.TransformPoint(cj.anchor);
                    cj.connectedAnchor = other.transform.InverseTransformPoint(w);
                }
                else cj.connectedAnchor = Env.V3(j.connectedAnchor);
            }
            else
            {
                cj.connectedBody = null;    // fixed to the world (H3VR: a kinematic frame slat)
                cj.connectedAnchor = j.connectedWorld != null ? Env.V3(j.connectedWorld) : rb.transform.TransformPoint(cj.anchor);
            }
            cj.enableCollision = j.enableCollision;
            cj.enablePreprocessing = j.preprocessing;
            cj.massScale = j.massScale;
            cj.connectedMassScale = j.connectedMassScale;
            if (j.breakForce > 0) cj.breakForce = j.breakForce;
            if (j.breakTorque > 0) cj.breakTorque = j.breakTorque;
            if (j.LowTwistLimit != null) cj.lowTwistLimit = new SoftJointLimit { limit = j.LowTwistLimit.limit, bounciness = j.LowTwistLimit.bounciness, contactDistance = j.LowTwistLimit.contactDistance };
            if (j.HighTwistLimit != null) cj.highTwistLimit = new SoftJointLimit { limit = j.HighTwistLimit.limit, bounciness = j.HighTwistLimit.bounciness, contactDistance = j.HighTwistLimit.contactDistance };
            if (j.Swing1Limit != null) cj.swing1Limit = new SoftJointLimit { limit = j.Swing1Limit.limit, bounciness = j.Swing1Limit.bounciness, contactDistance = j.Swing1Limit.contactDistance };
            if (j.Swing2Limit != null) cj.swing2Limit = new SoftJointLimit { limit = j.Swing2Limit.limit, bounciness = j.Swing2Limit.bounciness, contactDistance = j.Swing2Limit.contactDistance };
            if (j.TwistLimitSpring != null) cj.twistLimitSpring = new SoftJointLimitSpring { spring = j.TwistLimitSpring.spring, damper = j.TwistLimitSpring.damper };
            if (j.SwingLimitSpring != null) cj.swingLimitSpring = new SoftJointLimitSpring { spring = j.SwingLimitSpring.spring, damper = j.SwingLimitSpring.damper };
            if (j.projection != null)
            {
                cj.enableProjection = j.projection.enabled;
                cj.projectionDistance = j.projection.distance;
                cj.projectionAngle = j.projection.angle;
            }
            Stats.Joints++;
        }

        // ------------------------------------------------------------------------------------------------ ambience
        void Ambience(SceneData data, Dictionary<string, byte[]> files)
        {
            if (Plugin.CfgAmbience.Value != "H3VR" || data.ambience == null || string.IsNullOrEmpty(data.ambience.file)) return;
            if (!files.TryGetValue(data.ambience.file, out var wav)) return;
            var clip = Track(Wav.ToClip(wav, "F45 " + data.ambience.clip));
            if (clip == null) { Plugin.Log.LogWarning("[F45] ambience: the WAV could not be read"); return; }
            var go = new GameObject("F45 Ambience");
            go.transform.SetParent(root, false);
            var src = go.AddComponent<AudioSource>();
            src.clip = clip;
            src.loop = true;
            src.spatialBlend = 0f;
            src.volume = Mathf.Clamp01(data.ambience.volume) * Plugin.CfgAmbienceVolume.Value;
            src.playOnAwake = false;
            // the game plays its sound through FMOD; Unity's audio needs a listener of its own to be heard
            if (FindAnyObjectByType<AudioListener>() == null && HeadCamera != null)
                HeadCamera.gameObject.AddComponent<AudioListener>();
            src.Play();
            Stats.AmbiencePlaying = true;
        }

        // ------------------------------------------------------------------------------------------------ nav mesh
        void BuildNavMesh()
        {
            int agent = 0;
            var old = FindObjectsByType<NavMeshSurface>(FindObjectsInactive.Include, FindObjectsSortMode.None);
            foreach (var s in old) if (s != null && s.gameObject.scene == gameObject.scene) { agent = s.agentTypeID; break; }
            var go = new GameObject("F45 NavMesh");
            go.transform.SetParent(root, false);
            go.transform.position = SpawnPos;
            Surface = go.AddComponent<NavMeshSurface>();
            Surface.agentTypeID = agent;
            Surface.collectObjects = CollectObjects.Volume;
            Surface.center = new Vector3(0f, 0f, 60f);
            Surface.size = new Vector3(260f, 80f, 300f);
            Surface.useGeometry = NavMeshCollectGeometry.PhysicsColliders;
            Surface.layerMask = 1 << EnvironmentLayer;
            Surface.ignoreNavMeshAgent = true;
            Surface.ignoreNavMeshObstacle = true;
            Surface.BuildNavMesh();
            NavMeshBuilt = Surface.navMeshData != null;
            if (NavMeshBuilt)
            {
                var tri = NavMesh.CalculateTriangulation();
                Stats.NavMeshTriangles = tri.indices != null ? tri.indices.Length / 3 : 0;
            }
        }
    }

    internal class BuildStats
    {
        public string Variant, SkyShaderSource = "";
        public int Renderers, Materials, MaterialFallbacks, Textures, TextureFailures, LodGroups, Colliders, SurfacesAssigned,
                   SurfaceFallbacks, Bodies, Props, Shards, Shatterables, SodaCans, Grabbables, BinVolumes, SoundClips, ItemsWanted, ItemsResolved, ItemsSpawned, Joints, Lights, Errors, LightProbesOverwritten, NavMeshTriangles, DestroyedAssets;
        public long Triangles, TextureBytes, CacheBytes;
        public double BuildSeconds, CacheReadSeconds, NavMeshSeconds;
        public bool AmbiencePlaying;
        public Color AmbientUp, AmbientDown;
        public Vector3 AmbientScale = Vector3.one;   // 3.1: the trilight projection's correction to Unity's shading convention
        public readonly Dictionary<string, int> ColliderTypes = new Dictionary<string, int>();
        public readonly List<string> Stripped = new List<string>(), StripMissing = new List<string>(), UnknownRoots = new List<string>();

        public void CountCollider(string type)
        {
            Colliders++;
            ColliderTypes[type] = ColliderTypes.TryGetValue(type, out var n) ? n + 1 : 1;
        }
    }
}
