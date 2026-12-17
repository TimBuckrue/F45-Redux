// 4.3 self-test: -f45-autotest loop. For a crash seen twice while a level built at run time was left for the Hub
// (Unity's graphics thread in tlsf_free, inside GfxVersionManager::GarbageCollect). One start of the game enters a level
// and leaves it for the Hub again, over and over. Every step of every cycle is one line with the cycle's number and the
// time of day, in the log and in F45_loop_cycles.txt in the autotest's folder (written line by line, so a crash leaves
// the last step on disk). The game quits after the last cycle.
//   -f45-loop-cycles N                  cycles (100)
//   -f45-loop-level night|day|indoor    the level (night). indoor: the game's own Indoor Range, nothing built, the
//                                       control a player without this mod has
//   -f45-loop-stay S                    real seconds in the level before leaving (2)
//   -f45-loop-no-picture                no picture before leaving (default: one, as the self-tests take)
//   -f45-loop-no-light                  no flashlight (default: one spawned in each visit of a level, as the lights test
//                                       does, so the flashlights' kit comes down too)
// The teardown switches (-f45-teardown..., src\Teardown.cs) go on the same command line.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Footlong;
using Footlong.Content;
using UnityEngine;

namespace F45Redux
{
    public partial class Autotest
    {
        string cyclesFile;

        static bool Has(string name) => Array.IndexOf(Environment.GetCommandLineArgs(), name) >= 0;

        /// <summary>one step of one cycle: the log, and the cycles file at once</summary>
        void Cycle(int i, string what)
        {
            string line = $"{DateTime.Now.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture)} cycle {i:000} {what}";
            Log(line);
            if (lines.Count > 4000) lines.RemoveRange(0, 1000);      // the summary file keeps the end of a long run
            try { if (cyclesFile != null) File.AppendAllText(cyclesFile, line + Environment.NewLine); } catch (Exception) { }
        }

        static void UnpauseIfPaused()
        {
            try { if (Pause.IsPaused) Pause.ForceUnpauseGame(); } catch (Exception) { }
        }

        IEnumerator LoopRun(List<SceneDef> all)
        {
            int cycles = int.TryParse(Arg("-f45-loop-cycles"), out var c) && c > 0 ? c : 100;
            float stay = float.TryParse(Arg("-f45-loop-stay"), NumberStyles.Float, CultureInfo.InvariantCulture, out var s) && s >= 0f ? s : 2f;
            string which = (Arg("-f45-loop-level") ?? "night").ToLowerInvariant();
            if (which != "night" && which != "day" && which != "indoor") which = "night";
            bool indoor = which == "indoor";
            bool picture = !Has("-f45-loop-no-picture");
            bool light = !indoor && !Has("-f45-loop-no-light");
            var target = indoor
                ? all.FirstOrDefault(d => d != null && d.Guid == Registration.BorrowedGuid && !Registration.Defs.ContainsValue(d))
                : ExternalReference<SceneDef>.Create(Registration.RefIdOf(which)).GetAsset();
            cyclesFile = Path.Combine(_out, "F45_loop_cycles.txt");
            try { File.Delete(cyclesFile); } catch (Exception) { }
            Check("the loop's level found", target != null, target != null ? $"'{target.Name}'" : which + ": no SceneDef");
            if (target == null) { Summary(); finished = true; Application.Quit(5); yield break; }
            var given = Environment.GetCommandLineArgs().Where(a => a != null && (a.StartsWith("-f45-loop") || a.StartsWith("-f45-teardown") || a == "-force-gfx-direct")).ToArray();
            Cycle(0, $"loop: {cycles} cycles of {target.Name} and the Hub, {stay:F1} s in the level, picture {(picture ? "on" : "off")}, " +
                     $"flashlight {(light ? "on" : "off")}; leaving: {F45Teardown.Describe()}; arguments: {(given.Length > 0 ? string.Join(" ", given) : "none")}");

            F45Teardown.TakeNotes();
            var total = System.Diagnostics.Stopwatch.StartNew();
            int done = 0;
            for (int i = 1; i <= cycles; i++)
            {
                var one = System.Diagnostics.Stopwatch.StartNew();
                Stage($"cycle {i}: entering", 300f);
                Cycle(i, "entering " + target.Name);
                UnpauseIfPaused();
                FLSceneManager.SceneTransitionAsync(target, target.GameMode != null && target.GameMode.KeepPlayerStateFromHub, true);
                yield return new WaitForSecondsRealtime(0.5f);
                float t0 = Time.realtimeSinceStartup;
                LevelBuilder b = null;
                if (indoor)
                    while (!(Settled() && !InHub()) && Time.realtimeSinceStartup - t0 < 300f) yield return null;
                else
                {
                    while ((LevelBuilder.Current == null || !(LevelBuilder.Current.Built || LevelBuilder.Current.Failed)) && Time.realtimeSinceStartup - t0 < 300f) yield return null;
                    b = LevelBuilder.Current;
                    while (!Settled() && Time.realtimeSinceStartup - t0 < 300f) yield return null;
                }
                bool there = indoor ? Settled() && !InHub() && LevelBuilder.Current == null : b != null && b.Built;
                if (!there)
                {
                    Check($"cycle {i}: in {target.Name}", false, indoor ? "not settled after 300 s" : b == null ? "no level after 300 s" : b.Failure ?? "not built after 300 s");
                    break;
                }
                Cycle(i, $"in the level after {one.Elapsed.TotalSeconds:F1} s" + (b != null ? $" (built in {b.Stats.BuildSeconds:F1} s, {b.Created.Count} created assets)" : ""));
                yield return new WaitForSecondsRealtime(stay);
                var head = Singleton<Player>.I != null ? Singleton<Player>.I.Head : null;
                if (light)
                {
                    var d = F45Lights.Doc?.lights?.FirstOrDefault();
                    if (d != null && VendoLights.Defs.TryGetValue(d.id, out var def))
                    {
                        var at = (head != null ? head.position : Vector3.up) + (head != null ? Flat(head.forward) : Vector3.forward) * 1.5f;
                        GameObject made = null; bool got = false;
                        SpawnInto(def, at, g => { made = g; got = true; });
                        float tw = Time.realtimeSinceStartup;
                        while (!got && Time.realtimeSinceStartup - tw < 30f) yield return null;
                        var fl = made != null ? made.GetComponent<F45Light>() : null;
                        if (fl != null) { fl.Step(true, false, 0.05f); fl.Step(false, true, 0.05f); }
                        Cycle(i, fl != null ? $"flashlight {d.name} spawned, on {fl.IsOn}" : $"flashlight {d.name} not spawned ({VendoLights.LastError})");
                    }
                    else Cycle(i, "no flashlight to spawn (the flashlights are not in the Vendo)");
                }
                if (picture)
                {
                    Cycle(i, "picture");
                    var from = head != null ? head.position + Vector3.up * 0.3f : new Vector3(0f, 1.9f, 0f);
                    var to = head != null ? head.position + Flat(head.forward) * 10f : new Vector3(0f, 1f, 10f);
                    yield return StartCoroutine(Picture(b, "loop", from, to, 60f));
                }

                Stage($"cycle {i}: leaving", 300f);
                Cycle(i, "leaving for the Hub");
                UnpauseIfPaused();
                FLSceneManager.SceneTransitionAsync(CommonSceneDefs.Hub, keepPlayerState: false, keepPlayerHealth: false);
                yield return new WaitForSecondsRealtime(0.5f);
                float tr = Time.realtimeSinceStartup;
                while (!(Settled() && InHub()) && Time.realtimeSinceStartup - tr < 300f) yield return null;
                if (!InHub())
                {
                    Check($"cycle {i}: back in the Hub", false, $"not in the Hub after {Time.realtimeSinceStartup - tr:F0} s");
                    break;
                }
                Cycle(i, $"in the Hub after {Time.realtimeSinceStartup - tr:F1} s");
                // the level's assets go a few frames after the Hub loaded (src\Teardown.cs)
                float tp = Time.realtimeSinceStartup;
                while (F45Teardown.Pending > 0 && Time.realtimeSinceStartup - tp < 90f) yield return null;
                if (F45Teardown.Pending > 0)
                {
                    Check($"cycle {i}: the level was taken down", false, $"{F45Teardown.Pending} take-downs still waiting after 90 s");
                    break;
                }
                done++;
                Cycle(i, $"done in {one.Elapsed.TotalSeconds:F1} s: {F45Teardown.TakeNotes()}");
            }
            double each = done > 0 ? total.Elapsed.TotalSeconds / done : 0;
            Check($"{cycles} cycles of {target.Name} and the Hub", done == cycles, $"{done} cycles in {total.Elapsed.TotalSeconds:F0} s, {each:F1} s each");
            Summary();
            finished = true;
            yield return new WaitForSecondsRealtime(1f);
            Application.Quit();
        }
    }
}
