// Finding the game's shaders at runtime. Shaders in H3VR2's content are only in memory once something that uses them is
// loaded, and the borrowed Indoor Range uses no skybox, so "Skybox/Cubemap" may not be loaded at all:
//   1. Shader.Find, then every shader in memory;
//   2. Footlong Standard: the content system's persistent bundle lists it by name (container entry
//      98d29ba2a50cca248bc92115c95c6f97 in the converted footlong.base);
//   3. Skybox/Cubemap: the small content bundle that holds the game's "BlackSky" material and the shader
//      (footlong.base_dedup_5ff319d1, 20 KB, no dependencies), loaded through the content system's own LoadBundle so
//      its reference count stays right. 4.3: kept for the session instead of released when the level goes
//      (src\Teardown.cs).
using System;
using System.Collections;
using System.Reflection;
using Footlong.Content;
using UnityEngine;

namespace F45Redux
{
    internal static class GameShaders
    {
        const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
        internal const string FootlongStandardContainerName = "98d29ba2a50cca248bc92115c95c6f97";
        internal static readonly string[] SkyBundles = { "footlong.base_dedup_5ff319d1" };

        internal static string LastSource = "";

        internal static Shader InMemory(string name)
        {
            var s = Shader.Find(name);
            if (s != null) { LastSource = "Shader.Find"; return s; }
            foreach (var x in Resources.FindObjectsOfTypeAll<Shader>())
                if (x != null && x.name == name) { LastSource = "loaded objects"; return x; }
            return null;
        }

        internal static Shader FootlongStandard()
        {
            var s = InMemory(Materials.ShaderName);
            if (s != null) return s;
            try
            {
                var modules = (IDictionary)typeof(ContentLoadManager).GetField("ModulesByName", Any).GetValue(null);
                foreach (DictionaryEntry kv in modules)
                {
                    var bundle = kv.Value.GetType().GetField("PersistentBundle", Any)?.GetValue(kv.Value) as AssetBundle;
                    if (bundle == null) continue;
                    s = bundle.LoadAsset<Shader>(FootlongStandardContainerName);
                    if (s != null && s.name == Materials.ShaderName) { LastSource = "persistent bundle"; return s; }
                }
            }
            catch (Exception e) { Plugin.Log.LogWarning("[F45] looking for Footlong Standard in the persistent bundle: " + e.Message); }
            return null;
        }

        // a content bundle held for the level (released by Release)
        internal sealed class Held
        {
            internal object Data;
        }

        internal static Shader SkyboxCubemap(out Held held)
        {
            held = null;
            var s = InMemory("Skybox/Cubemap");
            if (s != null) return s;
            try
            {
                var cl = typeof(ContentLoadManager);
                var bundles = (IDictionary)cl.GetField("BundlesByName", Any).GetValue(null);
                var load = cl.GetMethod("LoadBundle", Any);
                var inc = cl.GetMethod("IncrementBundleRefCount", Any);
                foreach (var name in SkyBundles)
                {
                    if (!bundles.Contains(name)) continue;
                    var data = bundles[name];
                    load.Invoke(null, new[] { data });
                    // 4.3: a bundle kept for the session is counted once: Unity may have unloaded the unused shader
                    // object from it since, and loading it again from the same bundle needs no new count
                    if (session == null || !ReferenceEquals(session.Data, data))
                    {
                        inc.Invoke(null, new[] { data });
                        held = new Held { Data = data };
                    }
                    var ab = data.GetType().GetField("LoadedBundle", Any).GetValue(data) as AssetBundle;
                    if (ab == null) continue;
                    foreach (var m in ab.LoadAllAssets<Material>())
                        if (m != null && m.shader != null && m.shader.name == "Skybox/Cubemap") { LastSource = "content bundle " + name; return m.shader; }
                }
            }
            catch (Exception e) { Plugin.Log.LogWarning("[F45] loading the game's Skybox/Cubemap shader: " + e.Message); }
            return null;
        }

        static Held session;

        /// <summary>4.3: the level's hold on the sky shader's bundle is never released, so the bundle is not unloaded
        /// (AssetBundle.Unload(true)) while the level comes down (src\Teardown.cs). One hold for the session</summary>
        internal static void KeepForSession(Held held)
        {
            if (held?.Data == null) return;
            if (session == null || session.Data == null) session = held;
            else if (!ReferenceEquals(session.Data, held.Data)) session = held;      // the content system was initialized again
        }

        internal static void Release(Held held)
        {
            if (held?.Data == null) return;
            try
            {
                typeof(ContentLoadManager).GetMethod("DecrementBundleRefCount", Any).Invoke(null, new[] { held.Data });
            }
            catch (Exception e) { Plugin.Log.LogWarning("[F45] releasing the sky shader's bundle: " + e.Message); }
            held.Data = null;
        }
    }
}
