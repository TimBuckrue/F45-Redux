// 4.3: how the levels, the flashlights' kit, and the Thing Flinger's kit come down when the player leaves a scene.
//
// Two crashes on Unity's graphics thread (tlsf_free inside GfxVersionManager::GarbageCollect, which frees the version
// lists of destroyed graphics resources), each while a level built at run time was left for the Hub, put the old order
// under suspicion: the borrowed scene's lighting written back at BeforeSceneExit (RenderSettings, and the scene's own
// LightProbes asset), every created asset destroyed from OnDestroy while Unity tears the scene down, and content bundles
// unloaded (AssetBundle.Unload(true)) from the same OnDestroys: the sky shader's, and the bundles of the game items whose
// prefabs the grips and the flashlights borrow (the last handle's Release unloads the item's bundle at once, its
// materials and textures with it). The order now:
//   - BeforeSceneExit: the projectile bounds, the shading passes, and the post-processing go back (the game's global
//     state and render callbacks). The borrowed scene's lighting is left as it is. The next scene brings its own
//     RenderSettings and LightmapSettings, and the game unloads the borrowed scene's bundle, light probes included, as
//     soon as the next scene has loaded (FLSceneManager's sceneLoaded handler, ReleaseSceneBundle).
//   - LateFrames frames after the next scene has loaded: every created asset is destroyed, the borrowed item prefabs are
//     released, the light probes are put back only if they are still loaded (something kept the bundle), and the line
//     "level unloaded" is logged.
//   - The sky shader's content bundle (about 20 KB) stays loaded for the session instead of going with the level.
//
// The developer build reads these switches from the command line, so a loop (src\AutotestLoop.cs) can compare the old
// order with this one. The release build has none of them, and the defaults are the code.
//   -f45-teardown today                                   the old order: leave, unload, release
//   -f45-teardown-restore leave|leave-noprobes|after|none  when the lighting is put back (after)
//   -f45-teardown-destroy unload|leaving|late              when the created assets are destroyed and the borrowed
//                                                          prefabs released (late). "unload" is the old order, all of
//                                                          it from OnDestroy. "leaving" destroys the assets of a level
//                                                          and of its flashlights' kit at BeforeSceneExit, with the
//                                                          level switched off first; the Thing Flinger's kit, which
//                                                          has no BeforeSceneExit, and the prefabs then go late
//   -f45-teardown-frames N                                 the frames "late" waits after the next scene loaded (10)
//   -f45-teardown-skybundle keep|release                   the sky shader's content bundle (keep)
using System;
using System.Collections;
using System.Collections.Generic;
using Footlong;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace F45Redux
{
    internal static class F45Teardown
    {
        internal enum Restore { Leave, LeaveNoProbes, After, None }
        internal enum DestroyAt { Unload, Leaving, Late }

        internal static Restore RestoreMode = Restore.After;
        internal static DestroyAt DestroyMode = DestroyAt.Late;
        internal static int LateFrames = 10;
        internal static bool KeepSkyBundle = true;

        /// <summary>the longest the late step waits for the next scene, in real seconds</summary>
        const float WaitLimit = 60f;

        static bool hooked;
        static int loads, loadsAtExit = -1;

        /// <summary>for the loop: take-downs waiting for their late step, and those done</summary>
        internal static int Pending, Done;
        static readonly List<string> notes = new List<string>();

        /// <summary>for the loop: the take-downs' log lines since the last call</summary>
        internal static string TakeNotes()
        {
            string s = notes.Count > 0 ? string.Join(" | ", notes.ToArray()) : "nothing taken down";
            notes.Clear();
            return s;
        }

        internal static void Hook()
        {
            if (hooked) return;
            hooked = true;
            // after FLSceneManager's own handler (it subscribes at start, before any plugin), which releases the scene's bundle
            SceneManager.sceneLoaded += (s, m) => { if (m == LoadSceneMode.Single) loads++; };
            FLSceneManager.BeforeSceneExit += () => loadsAtExit = loads;
            bool given = false;
#if !RELEASE
            given = ReadSwitches();
#endif
            string line = "[F45] leaving a scene: " + Describe();
            if (given) Plugin.Log.LogInfo(line + " (set on the command line)");
            else Plugin.Verbose(line);
        }

        internal static string Describe() =>
            "lighting " + (RestoreMode == Restore.Leave ? "put back at leaving"
                : RestoreMode == Restore.LeaveNoProbes ? "put back at leaving, light probes not written"
                : RestoreMode == Restore.After ? "left to the next scene, light probes put back after the unload when still loaded"
                : "never put back") +
            ", created assets destroyed " + When() +
            ", sky shader bundle " + (KeepSkyBundle ? "kept for the session" : "released with the level");

        /// <summary>when the created assets go, for log lines</summary>
        internal static string When() =>
            DestroyMode == DestroyAt.Unload ? "with the scene"
                : DestroyMode == DestroyAt.Leaving ? "at leaving"
                : LateFrames + " frames after the next scene loaded";

        /// <summary>destroys the objects now (Unity does it at the end of the frame); the number destroyed</summary>
        internal static int DestroyNow(List<UnityEngine.Object> objects)
        {
            int n = 0;
            if (objects == null) return 0;
            foreach (var o in objects)
            {
                if (o == null) continue;
                try { UnityEngine.Object.Destroy(o); n++; } catch (Exception) { }
            }
            return n;
        }

        /// <summary>
        /// The created assets of something that is being destroyed: destroyed now with the "unload" switch, else
        /// LateFrames frames after the next scene has loaded (the next scene is the one after the last BeforeSceneExit, or
        /// none when no transition is under way), at most WaitLimit real seconds later. Then `done` gets the number
        /// destroyed and when, and returns the log line (null for none)
        /// </summary>
        internal static void Dispose(List<UnityEngine.Object> objects, Func<int, string, string> done)
        {
            var copy = objects != null ? new List<UnityEngine.Object>(objects) : new List<UnityEngine.Object>();
            if (DestroyMode != DestroyAt.Unload && Plugin.Instance != null)
            {
                int mark = loadsAtExit >= 0 && loadsAtExit == loads ? loads : -1;
                Pending++;
                try
                {
                    Plugin.Instance.StartCoroutine(Late(mark, copy, done));
                    return;
                }
                catch (Exception e)
                {
                    Pending--;
                    Plugin.Log.LogWarning("[F45] leaving a scene: the late step could not start, so the assets go now: " + e.Message);
                }
            }
            Finish(copy, done, "with the scene");
        }

        static IEnumerator Late(int mark, List<UnityEngine.Object> objects, Func<int, string, string> done)
        {
            float until = Time.realtimeSinceStartup + WaitLimit;
            while (mark >= 0 && loads == mark && Time.realtimeSinceStartup < until) yield return null;
            for (int i = 0; i < LateFrames; i++) yield return null;
            Pending--;
            Finish(objects, done, LateFrames + " frames after the next scene loaded");
        }

        static void Finish(List<UnityEngine.Object> objects, Func<int, string, string> done, string when)
        {
            int n = DestroyNow(objects);
            string line = null;
            try { line = done != null ? done(n, when) : null; }
            catch (Exception e) { Plugin.Log.LogWarning("[F45] leaving a scene: " + e.Message); }
            if (line != null)
            {
                if (notes.Count < 50) notes.Add(line);
                Plugin.Log.LogInfo("[F45] " + line);
            }
            Done++;
        }

#if !RELEASE
        static string Arg(string name)
        {
            var a = System.Environment.GetCommandLineArgs();
            for (int i = 0; i < a.Length - 1; i++) if (string.Equals(a[i], name, StringComparison.OrdinalIgnoreCase)) return a[i + 1].Trim().ToLowerInvariant();
            return null;
        }

        /// <summary>the investigation's switches. True when one was given</summary>
        static bool ReadSwitches()
        {
            bool any = false;
            void Bad(string name, string value) => Plugin.Log.LogWarning($"[F45] the switch {name} {value} is not known, so it is ignored.");
            var v = Arg("-f45-teardown");
            if (v != null)
            {
                if (v == "today") { RestoreMode = Restore.Leave; DestroyMode = DestroyAt.Unload; KeepSkyBundle = false; any = true; }
                else Bad("-f45-teardown", v);
            }
            v = Arg("-f45-teardown-restore");
            if (v != null)
            {
                if (v == "leave") RestoreMode = Restore.Leave;
                else if (v == "leave-noprobes") RestoreMode = Restore.LeaveNoProbes;
                else if (v == "after") RestoreMode = Restore.After;
                else if (v == "none") RestoreMode = Restore.None;
                else { Bad("-f45-teardown-restore", v); v = null; }
                any |= v != null;
            }
            v = Arg("-f45-teardown-destroy");
            if (v != null)
            {
                if (v == "unload") DestroyMode = DestroyAt.Unload;
                else if (v == "leaving") DestroyMode = DestroyAt.Leaving;
                else if (v == "late") DestroyMode = DestroyAt.Late;
                else { Bad("-f45-teardown-destroy", v); v = null; }
                any |= v != null;
            }
            v = Arg("-f45-teardown-frames");
            if (v != null)
            {
                if (int.TryParse(v, out var n) && n >= 0 && n <= 600) { LateFrames = n; any = true; }
                else Bad("-f45-teardown-frames", v);
            }
            v = Arg("-f45-teardown-skybundle");
            if (v != null)
            {
                if (v == "keep") KeepSkyBundle = true;
                else if (v == "release") KeepSkyBundle = false;
                else { Bad("-f45-teardown-skybundle", v); v = null; }
                any |= v != null;
            }
            return any;
        }
#endif
    }
}
