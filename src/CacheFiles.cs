// Reading the cache's binary files: started on a background thread as soon as a level is chosen, so the main thread
// only uploads (textures, meshes) when the scene is up.
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;

namespace Friendly45Range
{
    internal static class CacheFiles
    {
        static Task<Dictionary<string, byte[]>> _task;
        internal static long BytesRead;
        internal static double ReadSeconds;

        static string _variant;

        internal static void BeginPreload(string variant)
        {
            if (_task != null && !_task.IsFaulted && _variant == variant) return;
            var dir = Plugin.CacheDir;
            var scene = Plugin.Scene;
            _variant = variant;
            _task = Task.Run(() => ReadAll(dir, scene, variant));
        }

        static Dictionary<string, byte[]> ReadAll(string dir, SceneData scene, string variant)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var names = new List<string> { "meshes.bin" };
            foreach (var t in scene.textures) names.Add(t.file);
            if (scene.environment.TryGetValue(variant, out var env))
            {
                if (env.skybox != null && !string.IsNullOrEmpty(env.skybox.file)) names.Add(env.skybox.file);
                if (env.reflection != null && !string.IsNullOrEmpty(env.reflection.file)) names.Add(env.reflection.file);
            }
            if (scene.ambience != null && !string.IsNullOrEmpty(scene.ambience.file)) names.Add(scene.ambience.file);
            if (scene.breakables?.sfx != null) foreach (var s in scene.breakables.sfx) if (!string.IsNullOrEmpty(s.file)) names.Add(s.file);
            var d = new Dictionary<string, byte[]>();
            long n = 0;
            foreach (var name in names)
            {
                if (d.ContainsKey(name)) continue;
                var b = File.ReadAllBytes(Path.Combine(dir, name));
                d[name] = b;
                n += b.Length;
            }
            BytesRead = n;
            ReadSeconds = sw.Elapsed.TotalSeconds;
            return d;
        }

        internal static bool IsDone => _task != null && _task.IsCompleted;
        internal static Exception Error => _task?.Exception?.GetBaseException();

        internal static Dictionary<string, byte[]> Files => _task != null && _task.Status == TaskStatus.RanToCompletion ? _task.Result : null;

        // the files are only needed while a level is built; dropping them returns a few hundred MB
        internal static void Release() => _task = null;
    }
}
