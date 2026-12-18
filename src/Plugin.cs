// F45-Redux for RETUBED: H3VR's "Friendly 45 Range" (day) and "Spooky 45 Range" (night) as two H3VR2 sandbox
// levels, built at runtime from a cache the player's extractor makes from their own H3VR install.
//
// How it fits into the game (all verified against RETUBED's recovered source, port/src):
//   - The Hub's sandbox panel lists ContentLoadManager.GetAssetsOfType<SceneDef>() filtered by the Sandbox game mode and
//     ShowInMainMenu (SandboxPanel.Awake). Registration adds two SceneDefs to the content system's tables.
//   - Choosing one runs SosigGrinder -> FLSceneManager.SceneTransitionAsync(def) -> def.LoadSceneBundleAsync() ->
//     ContentLoadManager.LoadSceneBundleAsync(guid). Each def has its own guid, mapped to the Indoor Range's scene
//     bundle, so the game loads that scene (its player rig, managers, and Vendo) and this plugin then replaces its
//     geometry with Friendly 45.
//   - Leaving is the pause menu's "Return To Hub" button (PauseMenuSceneOptions, as the game's outdoor sandboxes have).
//   - 4.0: the cache is in BepInEx's cache folder and the plugin makes it itself on the first start (FirstRun.cs).
//   - 4.2: the mod is F45-Redux (it was Friendly 45 Range). Its config, settings section, and cache carry over from the
//     old name once, and it stays off while an old copy is still installed (Rename.cs).
//   - 4.3.1: whenever the mod has no levels to show, the Hub's sandbox panel has one tile that says why: the conversion's
//     step while it runs, or what is wrong and how to fix it (BuildingTile.cs, TileText.cs).
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace F45Redux
{
    [BepInPlugin(Guid, Name, Version)]
    public class Plugin : BaseUnityPlugin
    {
        public const string Guid = "retubed.mods.f45redux";
        public const string Name = "F45-Redux";
        public const string Version = "4.3.1";
        // 4.3: cache format 8, extractor 2.11.0 (H3VR's flashlights under lights/): an older cache is converted again once.
        // 2.11.1: the trees' wind mask at its real values (2.11.0 kept only 0 or 1)
        public const string MinExtractor = "2.11.1";
        public const int CacheFormat = 8;

        internal static Plugin Instance;
        internal static ManualLogSource Log;
        internal static string CacheDir;
        internal static string PluginDir;      // where the DLL is (and the shader bundle)
        internal static Manifest Manifest;
        internal static SceneData Scene;
        internal static bool Ready;

        // configuration
        internal static ConfigEntry<string> CfgCachePath;
        internal static ConfigEntry<string> CfgH3VRPath;
        internal static ConfigEntry<string> CfgLodMode;
        internal static ConfigEntry<float> CfgLodScale;
        internal static ConfigEntry<float> CfgDrawDistance;
        internal static ConfigEntry<float> CfgSun;
        internal static ConfigEntry<float> CfgAmbient;
        internal static ConfigEntry<float> CfgNightAmbient;
        internal static ConfigEntry<float> CfgNightMoon;
        internal static ConfigEntry<string> CfgAmbience;
        internal static ConfigEntry<float> CfgAmbienceVolume;
        internal static ConfigEntry<float> CfgEffectsVolume;
        internal static ConfigEntry<bool> CfgTargets;
        internal static ConfigEntry<bool> CfgItems;
        internal static ConfigEntry<bool> CfgExtraStands;
        internal static ConfigEntry<bool> CfgNavMesh;
        internal static ConfigEntry<bool> CfgIsolateVault;
        internal static ConfigEntry<bool> CfgShortGridText;
        internal static ConfigEntry<bool> CfgVerbose;
        internal static ConfigEntry<bool> CfgFoliageNormalsInHeadset;
        internal static ConfigEntry<string> CfgShadowNormals;
        internal static ConfigEntry<bool> CfgFlatNormals;

        void Awake()
        {
            Instance = this;
            Log = Logger;
            // 4.2: an old copy (Friendly 45 Range) has another GUID, so BepInEx loads it too. Both would register the
            // levels: this one stays off, binds nothing (no config file is written), and leaves the old copy's files alone
            if (OldCopyInstalled())
            {
                BuildingTile.Fail(Problem.OldCopy);      // 4.3.1: the Hub's tile says so too
                return;
            }
            MoveOldConfig();
            MoveOldSection();
            CfgH3VRPath = Config.Bind("General", "H3VRPath", "",
                "The folder H3VR is installed in, if the mod does not find it through Steam.");
            CfgCachePath = Config.Bind("General", "CachePath", "",
                "The folder for the levels converted from H3VR, if not BepInEx's cache folder.");
            CfgLodMode = Config.Bind("Graphics", "LodMode", "Full",
                new ConfigDescription("Full: H3VR's level-of-detail groups as they were. Lod0: always the most detailed models (more triangles).",
                    new AcceptableValueList<string>("Full", "Lod0")));
            CfgLodScale = Config.Bind("Graphics", "LodDistanceScale", 1f,
                new ConfigDescription("Multiplies the distances at which trees switch to simpler models (above 1: detailed models further out).",
                    new AcceptableValueRange<float>(0.25f, 4f)));
            CfgDrawDistance = Config.Bind("Graphics", "DrawDistance", 3000f,
                new ConfigDescription("Camera far clip in the level, meters (the game's own scenes use 1000; Friendly 45 has scenery 2.5 km out).",
                    new AcceptableValueRange<float>(500f, 10000f)));
            CfgSun = Config.Bind("Lighting", "SunIntensity", 1f,
                new ConfigDescription("Multiplies H3VR's sun intensity (day).", new AcceptableValueRange<float>(0f, 4f)));
            CfgAmbient = Config.Bind("Lighting", "AmbientIntensity", 1f,
                new ConfigDescription("Multiplies H3VR's ambient light (day).", new AcceptableValueRange<float>(0f, 4f)));
            // 3.3: new keys, so a config still holding the old taste-tuned 3 and 0.6 cannot keep the night too bright; the
            // old keys are ignored (one log line when they held other than their old defaults)
            CfgNightAmbient = Config.Bind("Lighting", "NightAmbient", 1f,
                new ConfigDescription("Multiplies H3VR's ambient light at night (Spooky 45). 1 is H3VR's own stored ambient, as H3VR shades it.", new AcceptableValueRange<float>(0f, 20f)));
            CfgNightMoon = Config.Bind("Lighting", "NightMoon", 0f,
                new ConfigDescription("A dim, cool directional moon at night, from high behind the firing line (H3VR has none). 0: no moon, as in H3VR.",
                    new AcceptableValueRange<float>(0f, 4f)));
            NoteOldNightKeys();
            CfgAmbience = Config.Bind("Audio", "Ambience", "H3VR",
                new ConfigDescription("H3VR: H3VR's own ambient loop (extracted). Game: H3VR2's forest ambience. Off: none.",
                    new AcceptableValueList<string>("H3VR", "Game", "Off")));
            CfgAmbienceVolume = Config.Bind("Audio", "AmbienceVolume", 0.7f,
                new ConfigDescription("Volume of H3VR's ambient loop.", new AcceptableValueRange<float>(0f, 1f)));
            CfgEffectsVolume = Config.Bind("Audio", "EffectsVolume", 1f,
                new ConfigDescription("Volume of H3VR's breaking sounds (clay pots, standees, soda cans), relative to H3VR's own levels.", new AcceptableValueRange<float>(0f, 2f)));
            CfgTargets = Config.Bind("Gameplay", "SteelTargets", true,
                "H3VR's steel targets (the hanging plates and the steel stands) and its default props (clay pots, cans, standees, tables, and more), with physics.");
            CfgExtraStands = Config.Bind("Gameplay", "ExtraSteelStands", false,
                "Also build the eleven steel target stands H3VR's scene contains but ships switched off (not in H3VR as you see it).");
            CfgItems = Config.Bind("Gameplay", "VaultItems", true,
                "Spawn H3VR2 stand-ins for the guns, magazines, and ammunition H3VR lays out on the tables (through the Vendo's own spawning).");
            CfgNavMesh = Config.Bind("Gameplay", "BuildNavMesh", true,
                "Build a navigation mesh over the range when it loads, so Sosigs spawned from the Vendo can walk.");
            CfgIsolateVault = Config.Bind("Gameplay", "OwnVaultScenes", true,
                "Vault scene saves made in these levels belong to them (not to the Indoor Range the level is built in).");
            CfgShortGridText = Config.Bind("Display", "ShortGridDescription", true,
                "In the sandbox panel's grid, show 'Sandbox Scene' under the name like the other levels (the full H3VR description is on the level's page).");
            CfgVerbose = Config.Bind("Debug", "Verbose", false, "Log every step of building the level.");
            CfgShadowNormals = Config.Bind("Graphics", "ShadowNormals", "Pixel", new ConfigDescription("How the shadow pass reads a surface's tilt. Pixel is the method of 3.1 to 3.3. Surface is the method of 3.4 to 3.8.", new AcceptableValueList<string>("Pixel", "Surface")));
            CfgFoliageNormalsInHeadset = Config.Bind("Debug", "FoliageNormalsInHeadset", true, "Use the trees' own normals for their shadows in the headset too.");
            CfgFlatNormals = Config.Bind("Debug", "FlatNormalMaps", true,
                "Surfaces without a normal map of their own get a flat one, so they are lit through the same shader path as the rest (off: the 2.4 behavior, for comparison).");

            F45Graphics.Bind(Config);
            RemoveOrphanedEntries();
            PluginDir = Path.GetDirectoryName(Info.Location) ?? ".";
            try
            {
                CacheDir = FirstRun.CacheDirFor(CfgCachePath.Value);
                // a good cache: the levels are on now, as before 4.0. Otherwise the cache is made in the background and
                // the levels come on when it is done; until then nothing is patched and the game runs as without the mod.
                if (FirstRun.Start(this))
                    Activate();
            }
            catch (Exception e)
            {
                Log.LogError("F45-Redux could not start (" + e.GetType().Name + ": " + e.Message + "). F45-Redux is off for now. The game runs without it.");
                BuildingTile.Fail(Problem.NotStarted);
            }
        }

        /// <summary>the cache is loaded: patch the game, register the levels. On the first start this runs when the
        /// background conversion has finished, in the same session. False when patching failed (the levels stay off).</summary>
        internal bool Activate()
        {
            if (Ready) return true;
            Harmony h = null;
            try
            {
                h = new Harmony(Guid);
                Patches.Apply(h);
                VendoLights.Patch(h);         // 4.3: the flashlights in the Vendo (its own failure leaves the levels on)
            }
            catch (Exception e)
            {
                try { h?.UnpatchSelf(); } catch (Exception) { }
                Log.LogError("F45-Redux: patching the game failed, the levels are off: " + e);
                BuildingTile.Fail(Problem.NotStarted);
                return false;
            }
            Ready = true;
            F45Textures.Check();
            F45SettingsPage.Install();
            Registration.Hook();
            VendoLights.Hook();
            F45LightStorage.Hook();       // 4.3: the flashlights' storage definition, made again after each content initialization
            PoseFiles.LoadBuiltIn();      // 4.3: the built-in hand poses, one log line
            F45Teardown.Hook();           // 4.3: when a scene's created assets go (src\Teardown.cs)
            SceneManager.sceneLoaded += OnSceneLoaded;
            Log.LogInfo($"F45-Redux {Version} is on. Converted levels: {CacheDir} ({Manifest.total_bytes / 1048576} MB, extractor {Manifest.extractor}, made {Manifest.created}).");
#if !RELEASE
            Autotest.MaybeStart(this);
#endif
            return true;
        }

        void OnApplicationQuit()
        {
            FirstRun.Quit();
        }

        /// <summary>3.3: the night entries before 3.3 (Lighting.NightAmbientIntensity, default 3; NightMoonIntensity, default
        /// 0.6) are no longer read; one line when the file still holds other values, so a changed setting is not lost silently</summary>
        void NoteOldNightKeys()
        {
            try
            {
                string path = Config.ConfigFilePath;
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;
                string section = "";
                var old = new List<string>();
                foreach (var raw in File.ReadAllLines(path))
                {
                    var line = raw.Trim();
                    if (line.StartsWith("[") && line.EndsWith("]")) { section = line.Substring(1, line.Length - 2).Trim(); continue; }
                    if (section != "Lighting" || line.StartsWith("#") || !line.Contains("=")) continue;
                    var key = line.Substring(0, line.IndexOf('=')).Trim();
                    var val = line.Substring(line.IndexOf('=') + 1).Trim();
                    float def = key == "NightAmbientIntensity" ? 3f : key == "NightMoonIntensity" ? 0.6f : float.NaN;
                    if (float.IsNaN(def)) continue;
                    bool parsed = float.TryParse(val, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v);
                    if (!parsed || Mathf.Abs(v - def) > 1e-4f) old.Add($"{key} = {val}");
                }
                if (old.Count > 0)
                    Log.LogInfo($"[F45] config: the old night entries {string.Join(", ", old.ToArray())} are no longer read (3.3: the night is H3VR's own). " +
                                $"Use Lighting.NightAmbient (1 = H3VR, now {CfgNightAmbient.Value}) and Lighting.NightMoon (0 = none, as in H3VR, now {CfgNightMoon.Value}) instead.");
            }
            catch (Exception e) { Log.LogWarning("[F45] config: reading the old night entries: " + e.Message); }
        }

        /// <summary>3.8: entries in this plugin's config file that no setting reads any more (left from earlier versions:
        /// Lighting.NightAmbientIntensity and NightMoonIntensity before 3.3) are dropped from the file, with one log line.
        /// BepInEx keeps such "orphaned" entries and writes them back on every save; its list is not public</summary>
        void RemoveOrphanedEntries()
        {
            try
            {
                var orphans = Orphans();
                if (orphans == null || orphans.Count == 0) return;
                var gone = orphans.Select(kv => $"{kv.Key.Section}.{kv.Key.Key} = {kv.Value}").ToList();
                orphans.Clear();
                Config.Save();
                OrphansRemoved = gone.Count;
                Log.LogInfo($"[F45] config: {gone.Count} entr{(gone.Count == 1 ? "y" : "ies")} no setting reads any more removed from the file: {string.Join(", ", gone.ToArray())}");
            }
            catch (Exception e) { Log.LogWarning("[F45] config: removing entries no longer read: " + e.Message); }
        }

        internal static int OrphansRemoved;

        /// <summary>BepInEx's entries read from the file that no Bind has claimed yet (not public in BepInEx 5)</summary>
        Dictionary<ConfigDefinition, string> Orphans()
        {
            var prop = typeof(ConfigFile).GetProperty("OrphanedEntries", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public);
            return prop?.GetValue(Config, null) as Dictionary<ConfigDefinition, string>;
        }

        /// <summary>4.2: true when a copy of the mod under its old name (Friendly45Range.dll, GUID
        /// retubed.mods.friendly45range) is installed, with one line that says what to do</summary>
        bool OldCopyInstalled()
        {
            try
            {
                var found = OldName.Copies(Paths.PluginPath);
                if (BepInEx.Bootstrap.Chainloader.PluginInfos.TryGetValue(OldName.Guid, out var info) && !string.IsNullOrEmpty(info?.Location) &&
                    !found.Exists(f => string.Equals(Path.GetFullPath(f), Path.GetFullPath(info.Location), StringComparison.OrdinalIgnoreCase)))
                    found.Add(info.Location);
                if (found.Count == 0) return false;
                var folders = found.Select(f => Path.GetDirectoryName(f)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                Log.LogWarning($"F45-Redux is off for now. Its older version {OldName.Title} is still installed in {string.Join(", ", folders)}. " +
                               $"Remove {OldName.Title} on the Mods page, then start the game again. Your settings and converted levels carry over.");
                return true;
            }
            catch (Exception e)
            {
                Log.LogWarning("[F45] looking for an older copy of the mod: " + e.Message);
                return false;
            }
        }

        /// <summary>4.2: the old config file becomes this plugin's, once. BepInEx made the ConfigFile (and read the file
        /// of the new GUID, absent then) in the plugin's constructor, before Awake; nothing is bound yet, so the old file
        /// is moved into place and read again here.</summary>
        void MoveOldConfig()
        {
            try
            {
                var from = OldName.MoveConfig(Config.ConfigFilePath);
                if (from == null) return;
                Config.Reload();
                Log.LogInfo($"[F45] config: the settings in {Path.GetFileName(from)} carried over to {Path.GetFileName(Config.ConfigFilePath)}.");
            }
            catch (Exception e)
            {
                Log.LogWarning($"[F45] config: the settings in {OldName.Guid}.cfg could not be carried over ({e.Message}). The defaults are used.");
            }
        }

        /// <summary>4.2: the values in [Friendly 45 Settings] move to [F45-Redux Settings], once. They are BepInEx's orphaned
        /// entries until bound, so they are moved there before anything is bound. A value the new section already has
        /// wins. The next save writes the new section, and the old one is gone from the file.</summary>
        void MoveOldSection()
        {
            try
            {
                var orphans = Orphans();
                if (orphans == null) return;
                var moved = new List<string>();
                foreach (var kv in orphans.Where(k => k.Key.Section == OldName.Section).ToList())
                {
                    orphans.Remove(kv.Key);
                    var def = new ConfigDefinition(F45Graphics.Section, kv.Key.Key);
                    if (orphans.ContainsKey(def)) continue;
                    orphans[def] = kv.Value;
                    moved.Add($"{kv.Key.Key} = {kv.Value}");
                }
                if (moved.Count > 0)
                    Log.LogInfo($"[F45] config: the values in [{OldName.Section}] moved to [{F45Graphics.Section}] ({string.Join(", ", moved.ToArray())}).");
            }
            catch (Exception e) { Log.LogWarning("[F45] config: moving the old settings section: " + e.Message); }
        }

        /// <summary>null when the cache at CacheDir is good and loaded (Manifest, Scene); otherwise why not, as a short
        /// sentence. Uses no Unity API: also run on a worker thread after the first start's conversion.</summary>
        internal static string LoadCache()
        {
            try
            {
                string why = CacheStore.Check(CacheDir, CacheFormat, MinExtractor, out var manifest);
                if (why != null)
                    return why;
                var scene = Newtonsoft.Json.JsonConvert.DeserializeObject<SceneData>(File.ReadAllText(Path.Combine(CacheDir, "scene.json")));
                if (scene == null || scene.renderers == null || scene.levels == null)
                    return "the converted copy of the levels could not be read (scene.json)";
                if (!CfgExtraStands.Value) DropExtraStands(scene);
                Manifest = manifest;
                Scene = scene;
                return null;
            }
            catch (Exception e)
            {
                return "the converted copy of the levels could not be read (" + e.GetType().Name + ": " + e.Message + ")";
            }
        }

        void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            if (mode != LoadSceneMode.Single)
                return;
            string variant = Registration.VariantOfCurrentScene();
            if (variant == null)
                return;
            Log.LogInfo($"[F45] {variant}: scene loaded ({scene.name}); building the level");
            LevelBuilder.Begin(this, scene, variant);
        }

        /// <summary>H3VR ships its "SteelTargets" stands switched off: unless asked for, they are not built (as in H3VR)</summary>
        static void DropExtraStands(SceneData d)
        {
            const string P = "SteelTargets/";
            var gone = new HashSet<string>();
            foreach (var b in d.bodies) if (b.path != null && b.path.StartsWith(P)) { b.mask = 0; gone.Add(b.name + "@" + string.Join(",", b.pos)); }
            foreach (var r in d.renderers) if (r.path != null && r.path.StartsWith(P)) r.mask = 0;
            foreach (var c in d.colliders) if (c.path != null && c.path.StartsWith(P)) c.mask = 0;
            if (d.lodgroups != null) foreach (var g in d.lodgroups) if (g.path != null && g.path.StartsWith(P)) g.mask = 0;
            if (d.points?.targets != null) d.points.targets.RemoveAll(t => gone.Contains(t.name + "@" + string.Join(",", t.pos)));
        }

        internal static void Verbose(string msg)
        {
            if (CfgVerbose != null && CfgVerbose.Value)
                Log.LogInfo("[F45] " + msg);
        }
    }
}
