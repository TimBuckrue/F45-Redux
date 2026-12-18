// 4.0: the plugin makes its own cache. When the converted copy of the levels is missing or older than this plugin
// needs, the bundled extractor (tools\extract_f45.py) runs on RETUBED's own Python in the background while the
// game keeps starting. Its progress goes to the BepInEx log (and console). When it is done the levels are registered
// in the same session. When anything is missing (H3VR, Python, the extractor) or the conversion fails, one error line
// says what to do, nothing is patched, and the game runs as if the mod were off. Nothing here throws into the game.
// 4.3.1: the Hub's sandbox panel tile shows the conversion's steps, and on a failure what is wrong and how to fix it
// (BuildingTile.cs, TileText.cs).
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using BepInEx;
using UnityEngine;

namespace F45Redux
{
    internal static class FirstRun
    {
        static Converter child;
        static volatile bool quitting;

        internal const string CacheFolder = "F45Redux";

        /// <summary>where the cache is: General.CachePath when set, else F45Redux in BepInEx's cache folder, which
        /// survives the mod's updates and its removal (the Mods page replaces or deletes the plugin's own folder)</summary>
        internal static string CacheDirFor(string setting) =>
            string.IsNullOrEmpty(setting?.Trim()) ? Path.Combine(Paths.CachePath, CacheFolder) : setting.Trim().Trim('"');

        /// <summary>the cache folders of 3.x: "cache" next to the DLL, and next to the DLL of a copy installed by hand</summary>
        static IEnumerable<string> OldPlaces()
        {
            yield return Path.Combine(Plugin.PluginDir, "cache");
            yield return Path.Combine(Path.Combine(Paths.PluginPath, OldName.Folder), "cache");
        }

        /// <summary>4.2: the cache of 4.0 and 4.1, BepInEx\cache\Friendly45Range, becomes BepInEx\cache\F45Redux (only when
        /// General.CachePath is empty: a folder the player chose stays where it is). One line either way.</summary>
        static void MoveRenamedCache()
        {
            if (!string.IsNullOrEmpty(Plugin.CfgCachePath?.Value?.Trim())) return;
            string old = Path.Combine(Paths.CachePath, OldName.Folder);
            var r = CacheStore.MoveRenamed(old, Plugin.CacheDir, out var why);
            if (r == CacheStore.Renamed.Moved)
                Plugin.Log.LogInfo($"Moved the converted levels from {old} to {Plugin.CacheDir}, where updates of the mod keep them.");
            else if (r == CacheStore.Renamed.Failed && CacheStore.Check(old, Plugin.CacheFormat, Plugin.MinExtractor, out _) == null)
            {
                Plugin.Log.LogWarning($"The converted levels in {old} could not be moved to {Plugin.CacheDir} ({why}). They are used where they are for now.");
                Plugin.CacheDir = old;
            }
            else if (r == CacheStore.Renamed.Failed)
                Plugin.Log.LogWarning($"The converted levels in {old} could not be moved to {Plugin.CacheDir} ({why}). They are made again instead.");
        }

        /// <summary>RETUBED's Python: the game is <RETUBED>\recompdata\game\RETUBED.exe, Python is <RETUBED>\app\python</summary>
        internal static string PythonPath()
        {
            var game = Paths.GameRootPath;
            var root = Path.GetDirectoryName(Path.GetDirectoryName(game.TrimEnd('\\', '/')) ?? "") ?? "";
            return Path.Combine(Path.Combine(Path.Combine(root, "app"), "python"), "python.exe");
        }

        internal static string ExtractorPath()
        {
#if !RELEASE
            if (TileTest.ExtractorPath() is string staged) return staged;     // 4.3.1: the tile's self-test
#endif
            return Path.Combine(Path.Combine(Plugin.PluginDir, "tools"), "extract_f45.py");
        }

        static bool HasArg(string name)
        {
            foreach (var a in Environment.GetCommandLineArgs())
                if (string.Equals(a, name, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        /// <summary>from Awake: true when the cache was good and the levels are on (as before 4.0); false when a
        /// conversion was started in the background or the mod is off</summary>
        internal static bool Start(Plugin plugin)
        {
#if !RELEASE
            if (TileTest.Arm(plugin)) return false;      // 4.3.1: -f45-stage, the tile's self-test (AutotestTile.cs)
#endif
            string why;
            using (var held = CacheStore.TryLock(Plugin.CacheDir))
            {
                if (held != null)
                {
                    MoveRenamedCache();
                    var from = CacheStore.Migrate(Plugin.CacheDir, OldPlaces(), m => Plugin.Log.LogWarning(m));
                    if (from != null)
                        Plugin.Log.LogInfo($"Moved the converted levels from {from} to {Plugin.CacheDir}, where updates of the mod keep them.");
                }
                why = Plugin.LoadCache();
                if (why == null) return true;
            }
            Plugin.Log.LogInfo(Converter.StartLine(Plugin.Version, why));
            // 4.3: a placeholder tile in the sandbox panel until the levels are ready. 4.3.1: begun before the conversion,
            // whose checks (the converter missing, ...) run at once and can fail before its first wait: 4.3 began it after
            // them, so a failure there left a "building" tile that never went
            BuildingTile.Begin(plugin);
            plugin.StartCoroutine(Run(plugin));
            return false;
        }

        /// <summary>the one error line, and (4.3.1) the tile in the Hub that says what is wrong and how to fix it</summary>
        static void Fail(string sentence, Problem problem)
        {
            BuildingTile.Fail(problem);
            Plugin.Log.LogError(sentence + Converter.Off);
        }

        static IEnumerator Run(Plugin plugin)
        {
            // 1. the lock: a second game (or a restart while the first one is still closing) waits for the first
            FileStream held = null;
            bool told = false;
            while ((held = CacheStore.TryLock(Plugin.CacheDir)) == null)
            {
                if (!told) Plugin.Log.LogInfo("Another copy of the game is converting the levels. Waiting for it to finish.");
                told = true;
                BuildingTile.Waiting();
                yield return new WaitForSecondsRealtime(3f);
                if (quitting) yield break;
            }
            try
            {
                if (told && Plugin.LoadCache() == null)
                {
                    held.Dispose();
                    held = null;
                    Activate(plugin, 0);
                    yield break;
                }
                var e = Convert(plugin);
                while (true)
                {
                    object cur;
                    try
                    {
                        if (!e.MoveNext()) break;
                        cur = e.Current;
                    }
                    catch (Exception ex)
                    {
                        Fail("F45-Redux stopped converting the levels after an error (" + ex.GetType().Name + ": " + ex.Message + ").", Problem.ConvertFailed);
                        break;
                    }
                    yield return cur;
                }
            }
            finally
            {
                held?.Dispose();
            }
        }

        static IEnumerator Convert(Plugin plugin)
        {
            string python = PythonPath(), script = ExtractorPath();
            // 4.3.1: the mod's own files first (a DLL copied without its tools folder), then RETUBED's Python
            if (!File.Exists(script))
            {
                Fail($"F45-Redux's converter is missing ({script}). Install the mod again from its zip.", Problem.MissingFiles);
                yield break;
            }
            if (!File.Exists(python))
            {
                Fail($"F45-Redux needs the Python that comes with RETUBED, and it is not at {python}. Update RETUBED to 0.2.15 or newer.", Problem.NoPython);
                yield break;
            }
            if (!CacheStore.IsOurs(Plugin.CacheDir))
            {
                Fail($"The cache folder {Plugin.CacheDir} holds other files. Set General.CachePath to an empty folder, or clear it.", Problem.CacheFolder);
                yield break;
            }
            foreach (var d in CacheStore.CleanLeftovers(Plugin.CacheDir))
                Plugin.Log.LogInfo("An unfinished conversion is still in " + d + " and could not be deleted.");
            int pid = Process.GetCurrentProcess().Id;
            string tmp = CacheStore.TempDir(Plugin.CacheDir, pid);
            bool noSteam = HasArg("-f45-no-steam");
#if !RELEASE
            noSteam |= TileTest.NoSteam;
#endif
            var args = Converter.Arguments(script, tmp, pid, Plugin.CfgH3VRPath.Value, noSteam);
            var relay = new ProgressRelay(2.0);
            var conv = new Converter();
            try
            {
                conv.Start(python, args, Path.GetDirectoryName(script));
                child = conv;
            }
            catch (Exception e)
            {
                conv.Dispose();
                Fail($"F45-Redux could not start its converter ({e.Message}).", Problem.ConvertFailed);
                yield break;
            }

            float t0 = Time.realtimeSinceStartup;
            while (true)
            {
                bool exited = conv.HasExited;
                Drain(conv, relay, Time.realtimeSinceStartup - t0);
                // 4.3.1: the tile shows the step the converter reported (it changes only when that does)
                BuildingTile.Progress(relay.Step, relay.Steps, relay.StepName, relay.CountDone, relay.CountTotal);
                if (exited) break;
                foreach (var o in relay.Tick(Time.realtimeSinceStartup - t0)) Say(o);
                yield return new WaitForSecondsRealtime(0.25f);
                if (quitting) yield break;
            }
            conv.WaitForOutput();
            Drain(conv, relay, Time.realtimeSinceStartup - t0);
            int code = conv.ExitCode;
            child = null;
            conv.Dispose();

            if (code != 0)
            {
                string log = Path.Combine(tmp, "extract_log.txt");
                string kept = Plugin.CacheDir + ".extract_log.txt";
                try { if (File.Exists(log)) File.Copy(log, kept, true); else kept = null; } catch (Exception) { kept = null; }
                try { Directory.Delete(tmp, true); } catch (Exception) { }
                if (Converter.DetailFor(code, relay) is string detail)
                    Plugin.Log.LogInfo(detail);
                else if (code != 8)
                    foreach (var t in relay.Tail) Plugin.Log.LogInfo("  converter: " + t);
                Fail(Converter.ErrorFor(code, relay, kept, Plugin.CacheDir), Converter.ProblemFor(code));
                yield break;
            }

            // 2. finished: the new cache takes the old one's place, and is read on a worker thread (scene.json is large)
            string err = null;
            bool done = false;
            var worker = new Thread(() =>
            {
                try
                {
                    CacheStore.Commit(tmp, Plugin.CacheDir);
                    err = Plugin.LoadCache();
                }
                catch (Exception e) { err = e.Message; }
                done = true;
            }) { IsBackground = true, Name = "F45 cache" };
            worker.Start();
            while (!done) yield return null;
            if (err != null)
            {
                Fail($"F45-Redux converted the levels, but the result could not be used: {err}", Problem.ConvertFailed);
                yield break;
            }
            Activate(plugin, relay.DoneSeconds ?? (Time.realtimeSinceStartup - t0));
        }

        static void Activate(Plugin plugin, double seconds)
        {
            if (seconds > 0)
                Plugin.Log.LogInfo(Converter.DoneLine(seconds, Plugin.Manifest.total_bytes, Plugin.CacheDir));
            BuildingTile.End();              // 4.3: the placeholder goes; the two levels take its place below, in this frame
            if (!plugin.Activate())
                return;
            int panels = Registration.AddToOpenPanels();
            if (Registration.Registrations == 0 && Registration.LastError != null)
                Plugin.Log.LogMessage("F45-Redux is ready. Restart the game to play it.");
            else if (panels < 0)
                Plugin.Log.LogMessage("F45-Redux is ready. Its levels appear in the Hub's sandbox panel the next time the Hub loads.");
            else
                Plugin.Log.LogMessage(Converter.Ready);
        }

        static void Say(ProgressRelay.Out o)
        {
            if (o.Level == ProgressRelay.Level.Warning) Plugin.Log.LogWarning(o.Text);
            else Plugin.Log.LogInfo(o.Text);
        }

        static void Drain(Converter conv, ProgressRelay relay, double now)
        {
            while (conv.TryRead(out var line))
                foreach (var o in relay.Line(line, now)) Say(o);
        }

        /// <summary>the game is closing: the converter stops (it also watches the game's process and stops by itself)</summary>
        internal static void Quit()
        {
            quitting = true;
            child?.Kill();
        }
    }
}
