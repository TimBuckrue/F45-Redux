// Friendly 45 Range for RETUBED: H3VR's "Friendly 45 Range" (day) and "Spooky 45 Range" (night) as two H3VR2 sandbox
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
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Friendly45Range
{
    [BepInPlugin(Guid, "Friendly 45 Range", Version)]
    public class Plugin : BaseUnityPlugin
    {
        public const string Guid = "retubed.mods.friendly45range";
        public const string Version = "3.1.0";
        public const string MinExtractor = "2.8.0";
        public const int CacheFormat = 7;

        internal static Plugin Instance;
        internal static ManualLogSource Log;
        internal static string CacheDir;
        internal static string PluginDir;      // where the DLL is: also Friendly45Range.grips.json (outside cache\, kept by reinstalls)
        internal static Manifest Manifest;
        internal static SceneData Scene;
        internal static bool Ready;

        // configuration
        internal static ConfigEntry<string> CfgCachePath;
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
        internal static ConfigEntry<bool> CfgFlatNormals;

        void Awake()
        {
            Instance = this;
            Log = Logger;
            CfgCachePath = Config.Bind("General", "CachePath", "",
                "Folder with the extracted cache (manifest.json, scene.json, ...). Empty: the 'cache' folder next to this plugin's DLL.");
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
            CfgNightAmbient = Config.Bind("Lighting", "NightAmbientIntensity", 3f,
                new ConfigDescription("Multiplies H3VR's ambient light at night. 1 is H3VR's stored value, which without H3VR's own color grading is pitch black; 3 approximates its night pictures.", new AcceptableValueRange<float>(0f, 20f)));
            CfgNightMoon = Config.Bind("Lighting", "NightMoonIntensity", 0.6f,
                new ConfigDescription("A dim, cool directional moon at night, from high behind the firing line, standing in for H3VR's spot light over the item station (H3VR2's renderer does not light these levels with added spot or point lights). 0: no moon (H3VR's darkness, the spot alone).",
                    new AcceptableValueRange<float>(0f, 4f)));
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
            CfgFlatNormals = Config.Bind("Debug", "FlatNormalMaps", true,
                "Surfaces without a normal map of their own get a flat one, so they are lit through the same shader path as the rest (off: the 2.4 behavior, for comparison).");

            F45Graphics.Bind(Config);
            PluginDir = Path.GetDirectoryName(Info.Location) ?? ".";
            CacheDir = string.IsNullOrEmpty(CfgCachePath.Value)
                ? Path.Combine(PluginDir, "cache")
                : CfgCachePath.Value;
            string why = LoadCache();
            if (why != null)
            {
                // the one clear line when the cache is missing or unusable: the levels do not appear, nothing is patched
                Log.LogWarning("Friendly 45 Range is inactive: " + why + " Run the extractor (see README.md) to create it.");
                return;
            }
            Ready = true;
            F45SettingsPage.Install();
            try
            {
                var h = new Harmony(Guid);
                Patches.Apply(h);
            }
            catch (Exception e)
            {
                Ready = false;
                Log.LogError("Friendly 45 Range: patching the game failed, the levels are off: " + e);
                return;
            }
            Registration.Hook();
            SceneManager.sceneLoaded += OnSceneLoaded;
            Log.LogInfo($"Friendly 45 Range {Version}: cache {CacheDir} ({Manifest.total_bytes / 1048576} MB, extractor {Manifest.extractor}, made {Manifest.created})");
            Autotest.MaybeStart(this);
        }

        string LoadCache()
        {
            try
            {
                string mp = Path.Combine(CacheDir, "manifest.json");
                if (!File.Exists(mp))
                    return "no extracted cache at " + CacheDir + ".";
                Manifest = Newtonsoft.Json.JsonConvert.DeserializeObject<Manifest>(File.ReadAllText(mp));
                if (Manifest == null || !Manifest.complete)
                    return "the cache at " + CacheDir + " is incomplete (the extractor did not finish).";
                if (Manifest.format != CacheFormat)
                    return $"the cache at {CacheDir} is format {Manifest.format} (extractor {Manifest.extractor}), this plugin {Version} reads format {CacheFormat} only (extractor {MinExtractor} or later): run the extractor again.";
                if (new System.Version(Manifest.extractor ?? "0.0.0") < new System.Version(MinExtractor))
                    return $"the cache at {CacheDir} was made by extractor {Manifest.extractor}; this plugin {Version} needs extractor {MinExtractor} or later: run the extractor again.";
                foreach (var kv in Manifest.files)
                {
                    var p = Path.Combine(CacheDir, kv.Key);
                    if (!File.Exists(p) || new FileInfo(p).Length != kv.Value.size)
                        return "the cache at " + CacheDir + " is damaged (" + kv.Key + " missing or the wrong size).";
                }
                Scene = Newtonsoft.Json.JsonConvert.DeserializeObject<SceneData>(File.ReadAllText(Path.Combine(CacheDir, "scene.json")));
                if (!CfgExtraStands.Value) DropExtraStands(Scene);
                if (Scene == null || Scene.renderers == null || Scene.levels == null)
                    return "scene.json in " + CacheDir + " could not be read.";
                return null;
            }
            catch (Exception e)
            {
                return "reading the cache at " + CacheDir + " failed (" + e.GetType().Name + ": " + e.Message + ").";
            }
        }

        void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            if (mode != LoadSceneMode.Single)
                return;
            string variant = Registration.VariantOfCurrentScene();
            if (variant == null)
                return;
            Log.LogInfo($"[Friendly45] {variant}: scene loaded ({scene.name}); building the level");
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
                Log.LogInfo("[Friendly45] " + msg);
        }
    }
}
