// 4.3.1: the Hub tile's self-test (developer build only), started from the command line instead of -f45-autotest:
//   -f45-stage tiles            nothing is converted: the tile shows each error case in turn (src\TileText.cs), and each
//                               is photographed and checked: its title and text drawn, not cut off, at a readable size
//   -f45-stage missing-files    the first start with the converter missing (as a DLL copied without its tools folder):
//                               the real path to the "missing files" tile
//   -f45-stage no-h3vr          the first start with H3VR not found (Steam not searched, General.H3VRPath empty): the
//                               real converter runs and fails, the tile shows the case. Needs -f45-tools
//   -f45-stage convert          a real first start: the tile's progress is photographed each time it changes, then the
//                               two levels must take its place. Needs -f45-tools and H3VR installed (about 2 minutes,
//                               about 860 MB in the test's BepInEx\cache\F45Redux-stage)
//   -f45-tools <folder>         where extract_f45.py is (the repository's tools folder): a test copy of the game has the
//                               DLL alone in its plugins folder
//   -f45-autotest-out <folder>  where the pictures and F45_tile_<case>.txt go
// The Hub's panels are drawn only for a player standing at them: each sits under a UIVolume (the game's), which switches
// its canvas off and fades its CanvasGroup to 0 while the head is outside the volume. So before the pictures the test
// puts the player at the Sandbox panel's volume, facing the panel, as a player walking up would, waits until the game
// shows the canvas at full alpha, makes sure the panel shows its grid (not a level's page), and scrolls the grid so the
// tile is in view when the grid scrolls. The check says what it found.
// The staged cases use a cache folder of their own (BepInEx\cache\F45Redux-stage in the test's BepInEx folder), never
// General.CachePath. Logs "[F45] tile test: N passed, M failed" and quits.
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using BepInEx;
using Footlong;
using Footlong.Content;
using TMPro;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using UnityEngine.UI;

namespace F45Redux
{
    public class TileTest : MonoBehaviour
    {
        internal static string Case;
        static string _out, _tools;
        internal static bool Armed => Case != null;
        internal static bool NoSteam => Case == "no-h3vr";
        const string StageFolder = "F45Redux-stage";
        static readonly string[] Cases = { "tiles", "missing-files", "no-h3vr", "convert" };

        int pass, fail, n;
        readonly List<string> lines = new List<string>();
        float limit = 600f;
        bool finished;

        const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
        static readonly FieldInfo contF = typeof(SandboxPanel).GetField("_sandboxGridContainer", Any);
        static readonly FieldInfo titleF = typeof(BackgroundZoomButton).GetField("TitleText", Any);
        static readonly FieldInfo defF = typeof(SandboxGridItem).GetField("_sceneDef", Any);
        static readonly FieldInfo gridPageF = typeof(SandboxPanel).GetField("_gridPage", Any);
        static readonly FieldInfo uvCanvasF = typeof(UIVolume).GetField("canvas", Any);
        static readonly FieldInfo uvGroupF = typeof(UIVolume).GetField("canvasGroup", Any);
        bool standing, listed;
        float lastBar = -1f;           // the bar's light share in the last picture, -1 when not drawn

        static string Arg(string name)
        {
            var a = Environment.GetCommandLineArgs();
            for (int i = 0; i < a.Length - 1; i++) if (a[i] == name) return a[i + 1];
            return null;
        }

        /// <summary>from FirstRun.Start: true when the run is "tiles" (nothing to convert, the mod stays off). For the
        /// other cases the first start goes on as a player's would, into the staged cache folder.</summary>
        internal static bool Arm(Plugin plugin)
        {
            var a = Environment.GetCommandLineArgs();
            if (Array.IndexOf(a, "-f45-stage") < 0 || Arg("-f45-stage") == "shot" || Arg("-f45-stage") == "reel") return false;     // AutotestShot.cs, AutotestReel.cs
            Case = (Arg("-f45-stage") ?? "tiles").ToLowerInvariant();
            if (Array.IndexOf(Cases, Case) < 0) Case = "tiles";
            _out = Arg("-f45-autotest-out") ?? Path.Combine(Paths.BepInExRootPath, "f45_autotest");
            _tools = Arg("-f45-tools");
            if (Array.IndexOf(a, "-f45-autotest-mute") >= 0) AudioListener.volume = 0f;
            Application.runInBackground = true;
            var go = new GameObject("F45 tile test");
            DontDestroyOnLoad(go);
            go.AddComponent<TileTest>();
            Plugin.Log.LogInfo($"[F45] tile test armed: {Case}, pictures to {_out}, tools {_tools ?? "(the plugin's own)"}");
            if (Case == "tiles")
            {
                BuildingTile.Fail(TileText.Problems[0]);
                return true;
            }
            Plugin.CacheDir = Path.Combine(Paths.CachePath, StageFolder);
            if (Case != "missing-files" && Directory.Exists(Plugin.CacheDir) && CacheStore.IsOurs(Plugin.CacheDir))
            {
                try { Directory.Delete(Plugin.CacheDir, true); }
                catch (Exception e) { Plugin.Log.LogWarning("[F45] tile test: the staged cache could not be cleared: " + e.Message); }
            }
            return false;
        }

        /// <summary>the extractor the staged first start runs, or null for the plugin's own</summary>
        internal static string ExtractorPath()
        {
            if (Case == "missing-files") return Path.Combine(Path.Combine(Plugin.PluginDir, "tools (staged as missing)"), "extract_f45.py");
            if (Case != null && !string.IsNullOrEmpty(_tools)) return Path.Combine(_tools, "extract_f45.py");
            return null;
        }

        void Log(string s) { Plugin.Log.LogInfo("[F45] " + s); lines.Add(s); }

        void Check(string what, bool ok, string detail)
        {
            n++;
            if (ok) pass++; else fail++;
            Log($"check {n:00} {(ok ? "PASS" : "FAIL")} {what}: {detail}");
        }

        void Start() { StartCoroutine(Run()); }

        void Update()
        {
            if (finished || Time.realtimeSinceStartup < limit) return;
            Check("watchdog", false, $"the tile test took more than {limit:F0} s");
            End(3);
        }

        void OnApplicationQuit()
        {
            if (finished) return;
            Check("the tile test ran to its end", false, "the game quit first");
            Summary();
        }

        void End(int code = 0)
        {
            finished = true;
            Summary();
            Application.Quit(code);
        }

        void Summary()
        {
            Plugin.Log.LogMessage($"[F45] tile test: {pass} passed, {fail} failed");
            try { File.WriteAllLines(Path.Combine(_out, $"F45_tile_{Case}.txt"), lines); } catch (Exception) { }
            try
            {
                foreach (var l in BepInEx.Logging.Logger.Listeners)
                    if (l is BepInEx.Logging.DiskLogListener d) d.LogWriter?.Flush();
            }
            catch (Exception) { }
        }

        static bool InHub()
        {
            if (Singleton<Player>.I == null || FLSceneManager.IsLoadingNewScene || FLSceneManager._loadingScreen != null) return false;
            var s = FindAnyObjectByType<SceneSettings>();
            if (s == null || s.SceneDef == null) return false;
            try { return s.SceneDef == CommonSceneDefs.Hub; } catch (Exception) { return false; }
        }

        static List<SandboxPanel> Panels() =>
            Resources.FindObjectsOfTypeAll<SandboxPanel>().Where(p => p != null && p.gameObject.scene.IsValid()).ToList();

        static int TilesIn(SandboxPanel p) =>
            p.GetComponentsInChildren<Transform>(true).Count(t => t != null && t.name == BuildingTile.TileName && t.gameObject.activeSelf);

        IEnumerator Run()
        {
            Directory.CreateDirectory(_out);
            limit = Case == "convert" ? 1000f : 700f;
            Log($"tile test {Case}: waiting for the Hub");
            while (!InHub()) yield return new WaitForSecondsRealtime(0.5f);
            yield return new WaitForSecondsRealtime(3f);
            Log($"the Hub is up at {Time.realtimeSinceStartup:F0} s");

            if (Case == "tiles")
            {
                yield return StartCoroutine(StandAtPanel());
                foreach (var p in TileText.Problems)
                {
                    BuildingTile.Fail(p);
                    yield return new WaitForSecondsRealtime(1f);
                    yield return StartCoroutine(Shoot("error_" + p, TileText.Title(p), TileText.Text(p)));
                }
                Placement();
                End();
                yield break;
            }
            if (Case == "missing-files" || Case == "no-h3vr")
            {
                var want = Case == "missing-files" ? Problem.MissingFiles : Problem.NoH3VR;
                float t0 = Time.realtimeSinceStartup;
                while (BuildingTile.Problem == Problem.None && Time.realtimeSinceStartup - t0 < 180f) yield return new WaitForSecondsRealtime(0.5f);
                Check($"the first start ends in the case {want}", BuildingTile.Problem == want, $"{BuildingTile.Problem}, levels registered {Registration.Defs.Count}");
                yield return StartCoroutine(StandAtPanel());
                yield return new WaitForSecondsRealtime(1f);
                yield return StartCoroutine(Shoot("staged_" + Case, TileText.Title(want), TileText.Text(want)));
                Placement();
                Check("no level is registered", Registration.Defs.Count == 0 && !Plugin.Ready, $"{Registration.Defs.Count} levels, on {Plugin.Ready}");
                End();
                yield break;
            }
            yield return StartCoroutine(Convert());
            End();
        }

        /// <summary>the first inactive object above t, for the check's detail</summary>
        static string Inactive(Transform t)
        {
            string first = null;
            for (var x = t; x != null; x = x.parent) if (!x.gameObject.activeSelf) first = x.name;
            return first != null ? $"'{first}' is switched off" : "all its parents are on";
        }

        /// <summary>the player at the Sandbox panel as a player walking up to it: in its UIVolume, facing it, until the
        /// game shows its canvas at full alpha; the panel on its grid; the tile scrolled into view. One check, with what
        /// was found (the volume, the alpha, the grid, the scroll)</summary>
        IEnumerator StandAtPanel()
        {
            var panel = Panels().FirstOrDefault(BuildingTile.IsSandboxPanel);
            if (panel == null) { Check("standing at the Sandbox panel, the game shows it", false, "no Sandbox panel"); yield break; }
            UIVolume uv = null;
            var vols = FindObjectsByType<UIVolume>(FindObjectsInactive.Include, FindObjectsSortMode.None);
            foreach (var v in vols)
            {
                var c = uvCanvasF?.GetValue(v) as Canvas;
                if (c != null && (panel.transform.IsChildOf(c.transform) || c.transform.IsChildOf(panel.transform))) { uv = v; break; }
            }
            if (uv == null)
            {
                Check("standing at the Sandbox panel, the game shows it", false, $"no UIVolume's canvas holds the panel '{panel.name}' ({vols.Length} UIVolumes: " +
                      string.Join(", ", vols.Select(v => v.name + " -> " + ((uvCanvasF?.GetValue(v) as Canvas)?.name ?? "no canvas")).ToArray()) + "); " + Inactive(panel.transform));
                yield break;
            }
            var vol = uv.GetComponent<Volume>();
            var group = uvGroupF?.GetValue(uv) as CanvasGroup;
            var canvas = uvCanvasF.GetValue(uv) as Canvas;
            var p = Singleton<Player>.I;
            if (vol != null && p != null)
            {
                var target = vol.transform.TransformPoint(vol.shape == Volume.Shape.Box ? vol.boxBounds.center : vol.shapeCenter);
                var offset = p.Head.position - p.transform.position;
                var face = Vector3.ProjectOnPlane(panel.transform.position - target, Vector3.up);
                if (face.sqrMagnitude < 1e-4f) face = Vector3.ProjectOnPlane(panel.transform.forward, Vector3.up);
                try { p.Teleport(target - offset, face.normalized); } catch (Exception e) { Log("teleport to the panel: " + e.Message); }
            }
            float t0 = Time.realtimeSinceStartup;
            while (!(uv.canvasActive && (group == null || group.alpha > 0.99f)) && Time.realtimeSinceStartup - t0 < 10f) yield return null;
            // the grid, not a level's page (the game's own way back to it)
            var grid = gridPageF?.GetValue(panel) as GameObject;
            bool wasGrid = grid == null || grid.activeSelf;
            if (!wasGrid) { try { panel.ReturnToGrid(); } catch (Exception e) { Log("ReturnToGrid: " + e.Message); } }
            for (int i = 0; i < 5; i++) yield return null;
            Canvas.ForceUpdateCanvases();
            // the tile in view: a grid that scrolls is moved to its end, where the tile stands (last)
            string scroll = "the grid does not scroll";
            var tile = BuildingTile.Tiles.FirstOrDefault(x => x.Go != null);
            var sr = tile != null ? tile.Go.GetComponentInParent<ScrollRect>(true) : null;
            if (sr != null && tile != null)
            {
                bool before = InView(sr, (RectTransform)tile.Go.transform);
                if (!before)
                {
                    if (sr.vertical) sr.verticalNormalizedPosition = 0f;
                    if (sr.horizontal) sr.horizontalNormalizedPosition = 1f;
                    Canvas.ForceUpdateCanvases();
                }
                scroll = $"the grid scrolls; the tile was {(before ? "in view" : "out of view, scrolled to the end")}, now {(InView(sr, (RectTransform)tile.Go.transform) ? "in view" : "still out of view")}";
            }
            standing = uv.canvasActive && (group == null || group.alpha > 0.99f) && tile != null && tile.Go.activeInHierarchy;
            Camera head = null;
            try { head = Camera.main; } catch (Exception) { }
            Check("standing at the Sandbox panel, the game shows it", standing,
                  $"volume '{uv.name}', head inside {(vol != null && p != null ? vol.ContainsPoint(p.Head.position).ToString() : "unknown")}, canvas '{canvas?.name}' on {uv.canvasActive}, " +
                  $"alpha {(group != null ? group.alpha.ToString("F2") : "no group")}, grid shown {(wasGrid ? "already" : "after ReturnToGrid")}, {scroll}, " +
                  $"tile drawn {(tile != null && tile.Go.activeInHierarchy)}{(tile != null && !tile.Go.activeInHierarchy ? " (" + Inactive(tile.Go.transform) + ")" : "")}, " +
                  $"the head camera {(head != null && canvas != null ? ((head.cullingMask & (1 << canvas.gameObject.layer)) != 0 ? "draws" : "does not draw") + " its layer" : "unknown")}");
        }

        static bool InView(ScrollRect sr, RectTransform item)
        {
            var vp = sr.viewport != null ? sr.viewport : (RectTransform)sr.transform;
            var a = new Vector3[4]; var b = new Vector3[4];
            vp.GetWorldCorners(a); item.GetWorldCorners(b);
            Vector3 lo = vp.InverseTransformPoint(a[0]), hi = vp.InverseTransformPoint(a[2]);
            foreach (var w in b)
            {
                var q = vp.InverseTransformPoint(w);
                if (q.x < lo.x - 0.5f || q.x > hi.x + 0.5f || q.y < lo.y - 0.5f || q.y > hi.y + 0.5f) return false;
            }
            return true;
        }

        /// <summary>the tile is in the Sandbox mode's panel, once, and in no other panel</summary>
        void Placement()
        {
            var panels = Panels();
            var sandbox = panels.Where(BuildingTile.IsSandboxPanel).ToList();
            var other = panels.Where(p => !BuildingTile.IsSandboxPanel(p)).ToList();
            Check("one tile in the Sandbox panel, none in the other panels", sandbox.Count > 0 && sandbox.All(p => TilesIn(p) == 1) && other.All(p => TilesIn(p) == 0),
                  $"Sandbox panels {sandbox.Count} with {string.Join(",", sandbox.Select(p => TilesIn(p).ToString()).ToArray())} tile(s), other panels {other.Count} with {other.Sum(TilesIn)}");
            var t = BuildingTile.Tiles.FirstOrDefault(x => x.Go != null);
            if (t == null) return;
            bool selectable = t.Go.GetComponent<SandboxGridItem>() != null || t.Go.GetComponentsInChildren<Selectable>(true).Any(s => s.enabled) ||
                              t.Go.GetComponentsInChildren<Graphic>(true).Any(g => g.raycastTarget);
            Check("the tile cannot be selected", !selectable, "no grid item, no enabled button, no raycast target");
        }

        IEnumerator Convert()
        {
            yield return StartCoroutine(StandAtPanel());
            float t0 = Time.realtimeSinceStartup;
            var texts = new List<string>();
            var bars = new List<float>();
            var fracs = new List<float>();
            string last = null;
            float lastShot = -99f;
            int shots = 0;
            while (BuildingTile.Problem == Problem.None && Registration.Defs.Count < 2 && Time.realtimeSinceStartup - t0 < 600f)
            {
                string now = BuildingTile.TextNow;
                if (now != last || Time.realtimeSinceStartup - lastShot > 20f)
                {
                    if (now != last) { texts.Add(now); fracs.Add(BuildingTile.DoneNow); }
                    last = now;
                    lastShot = Time.realtimeSinceStartup;
                    yield return new WaitForSecondsRealtime(0.6f);       // drawn by the tile's own poll
                    if (BuildingTile.Problem != Problem.None || Registration.Defs.Count >= 2) break;
                    yield return StartCoroutine(Shoot($"progress_{++shots:00}", TileText.BuildingTitle, BuildingTile.TextNow == now ? now : null));
                    if (lastBar >= 0f) bars.Add(lastBar);
                    if (shots == 1) Placement();
                }
                yield return new WaitForSecondsRealtime(0.25f);
            }
            Log($"conversion over after {Time.realtimeSinceStartup - t0:F0} s: {texts.Count} texts: {string.Join(" | ", texts.ToArray())}");
            Check("the conversion ended in the levels", BuildingTile.Problem == Problem.None && Registration.Defs.Count == 2, $"problem {BuildingTile.Problem}, levels {Registration.Defs.Count}");
            var steps = texts.Where(x => x.StartsWith("Step ")).Select(x => int.Parse(x.Split(' ')[1])).ToList();
            Check("the progress text changed over time, step by step, never back", texts.Count >= 5 && steps.Count >= 4 && steps.Zip(steps.Skip(1), (a, b) => b >= a).All(x => x),
                  $"{texts.Count} texts, steps {string.Join(",", steps.Select(s => s.ToString()).ToArray())}");
            Check("the bar only grew and stayed under full", fracs.Zip(fracs.Skip(1), (a, b) => b >= a).All(x => x) && fracs.All(f => f < 1f),
                  string.Join(",", fracs.Select(f => f.ToString("0.00")).ToArray()));
            Check("a counted percent was shown (the textures)", texts.Any(x => x.Contains("textures") && x.EndsWith("%")), "");
            Check("by picture, the bar's light part grew between the progress pictures", bars.Count >= 2 && bars.Last() > bars.First() + 0.1f && bars.Zip(bars.Skip(1), (a, b) => b >= a - 0.02f).All(x => x),
                  $"{bars.Count} pictures with the bar drawn: {string.Join(",", bars.Select(f => f.ToString("0.00")).ToArray())}");
            Check("the tile named the levels as the owner wants", texts.Any(x => x.EndsWith(", Friendly 45")) && texts.Any(x => x.EndsWith(", Spooky 45")) && !texts.Any(x => x.Contains("the day level") || x.Contains("the night level")),
                  string.Join(" | ", texts.Where(x => x.Contains("45")).ToArray()));
            yield return new WaitForSecondsRealtime(1.5f);
            var panels = Panels();
            int left = panels.Sum(TilesIn);
            Check("the tile left the panel", left == 0 && BuildingTile.Removed > 0, $"{left} left, removed {BuildingTile.Removed}");
            var sandbox = panels.Where(BuildingTile.IsSandboxPanel).ToList();
            var listedIn = new Func<SandboxPanel, int>(p => p.GetComponentsInChildren<SandboxGridItem>(true).Count(g => defF != null && defF.GetValue(g) is Footlong.Content.SceneDef d && Registration.Defs.ContainsValue(d)));
            Check("both levels took its place in the Sandbox panel, and in no other", sandbox.Count > 0 && sandbox.All(p => listedIn(p) == 2) && panels.Where(p => !BuildingTile.IsSandboxPanel(p)).All(p => listedIn(p) == 0),
                  string.Join(", ", panels.Select(p => $"{p.name}: {listedIn(p)}").ToArray()));
            // the grid with the levels, as the player sees it now
            var cont = sandbox.Select(p => contF?.GetValue(p) as RectTransform).FirstOrDefault(c => c != null && c.gameObject.activeInHierarchy);
            if (cont != null) yield return StartCoroutine(Picture(cont, "levels", null));
        }

        /// <summary>the first tile: its texts as expected, laid out within the tile at a readable size, then a picture in
        /// which both are drawn and no letter touches the tile's edges</summary>
        IEnumerator Shoot(string name, string wantTitle, string wantText)
        {
            var t = BuildingTile.Tiles.FirstOrDefault(x => x.Go != null);
            if (t == null) { Check($"{name}: a tile is in the panel", false, "none"); yield break; }
            if (!t.Go.activeInHierarchy || !standing)
            {
                yield return StartCoroutine(StandAtPanel());
                t = BuildingTile.Tiles.FirstOrDefault(x => x.Go != null);
                if (t == null || !t.Go.activeInHierarchy) { Check($"{name}: the tile's panel is shown in the Hub", false, t == null ? "no tile" : "its panel is not active: " + Inactive(t.Go.transform)); yield break; }
            }
            Canvas.ForceUpdateCanvases();
            if (!listed)
            {
                listed = true;
                Log("the tile's graphics: " + string.Join("; ", t.Go.GetComponentsInChildren<Graphic>(true).Select(g =>
                    $"{g.name} {g.GetType().Name} on {g.enabled && g.gameObject.activeInHierarchy} color {g.color} material {(g.material != null ? g.material.name : "none")}").ToArray()));
            }
            var title = t.Title ?? t.Overlay;
            var desc = t.Desc;
            title?.ForceMeshUpdate();
            desc?.ForceMeshUpdate();
            string shownTitle = t.Title != null ? t.Title.text : t.Overlay?.text;
            string shownText = desc != null ? desc.GetParsedText() : null;      // without the <nobr> tags
            Check($"{name}: the tile says it", t.Title != null ? t.Title.text == wantTitle && (wantText == null || shownText == wantText) : (t.Overlay != null && t.Overlay.text.StartsWith(wantTitle)),
                  $"'{shownTitle}' / '{shownText}'");
            // the size of a level's title next to it: the tile's own may shrink to fit one line, but not past half of it
            var cont = t.Go.transform.parent;
            float refTitle = 0f;
            if (cont != null && titleF != null)
                foreach (var g in cont.GetComponentsInChildren<SandboxGridItem>(true))
                    if (titleF.GetValue(g) is TMP_Text tt && tt.fontSize > refTitle) refTitle = tt.fontSize;
            if (t.Title != null && desc != null)
            {
                var ti = t.Title.textInfo; var di = desc.textInfo;
                var tb = t.Title.textBounds; var tr = t.Title.rectTransform.rect;
                bool inside = tb.min.x >= tr.xMin - 0.5f && tb.max.x <= tr.xMax + 0.5f;
                Check($"{name}: the title is one line, whole, within its box, no larger than a level's title and at least half of it",
                      ti.lineCount == 1 && !t.Title.isTextOverflowing && t.Title.firstOverflowCharacterIndex < 0 && inside &&
                      (refTitle <= 0f || (t.Title.fontSize >= refTitle * 0.5f && t.Title.fontSize <= refTitle + 0.5f)),
                      $"{ti.lineCount} line(s), size {t.Title.fontSize:F1} (a level's {refTitle:F1}, the tile's {t.Title.fontSizeMin:F1} to {t.Title.fontSizeMax:F1}), overflowing {t.Title.isTextOverflowing}, " +
                      $"letters {tb.min.x:F1} to {tb.max.x:F1} in a box {tr.xMin:F1} to {tr.xMax:F1}");
                // 4.3.1: "F45-Redux" on one line (the first game run broke it after the hyphen)
                var chars = new System.Text.StringBuilder();
                for (int i = 0; i < di.characterCount; i++) chars.Append(di.characterInfo[i].character);
                int at = chars.ToString().IndexOf("F45-Redux", StringComparison.Ordinal);
                bool together = at < 0 || di.characterInfo[at].lineNumber == di.characterInfo[at + 8].lineNumber;
                var lineTexts = new List<string>();
                for (int l = 0; l < di.lineCount; l++)
                {
                    var li = di.lineInfo[l];
                    int a0 = li.firstCharacterIndex, a1 = Mathf.Min(li.lastCharacterIndex, chars.Length - 1);
                    lineTexts.Add(a1 >= a0 && a0 >= 0 ? chars.ToString(a0, a1 - a0 + 1).Trim() : "");
                }
                Check($"{name}: the text is at most two lines, whole, at least 55% of its full size, F45-Redux not broken",
                      di.lineCount >= 1 && di.lineCount <= 2 && !desc.isTextOverflowing && desc.firstOverflowCharacterIndex < 0 && desc.fontSize >= desc.fontSizeMax * 0.55f && together,
                      $"{di.lineCount} line(s) '{string.Join("' / '", lineTexts.ToArray())}', size {desc.fontSize:F1} of {desc.fontSizeMax:F1}, overflowing {desc.isTextOverflowing}, F45-Redux {(at < 0 ? "not in the text" : together ? "on one line" : "broken across lines")}");
            }
            yield return StartCoroutine(Picture((RectTransform)t.Go.transform, name, t));
        }

        IEnumerator Picture(RectTransform target, string name, BuildingTile.Tile t)
        {
            const int W = 1200, H = 600;
            var c = new Vector3[4]; target.GetWorldCorners(c);
            var center = (c[0] + c[2]) * 0.5f;
            float h = Vector3.Distance(c[0], c[1]), w = Vector3.Distance(c[1], c[2]);
            const float fov = 30f;
            float tan = Mathf.Tan(fov * 0.5f * Mathf.Deg2Rad);
            float dist = Mathf.Max(h * 0.5f / tan, w * 0.5f / (tan * W / H)) * 1.3f;
            var rt = new RenderTexture(W, H, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB) { name = "F45 tile test " + name, antiAliasing = 2 };
            rt.Create();
            var go = new GameObject("F45 tile test camera");
            var cam = go.AddComponent<Camera>();
            cam.stereoTargetEye = StereoTargetEyeMask.None;
            cam.targetTexture = rt;
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0f, 0f, 0.35f, 1f);
            cam.nearClipPlane = Mathf.Max(0.01f, dist * 0.5f);
            cam.farClipPlane = dist * 2f;
            cam.fieldOfView = fov;
            cam.cullingMask = 1 << target.gameObject.layer;      // the panel's UI only: the player standing at it is not in the way
            var data = go.AddComponent<UniversalAdditionalCameraData>();
            data.renderPostProcessing = false;
            go.transform.position = center - target.forward * dist;
            go.transform.rotation = Quaternion.LookRotation(target.forward, target.up);
            yield return new WaitForEndOfFrame();
            yield return new WaitForEndOfFrame();
            var prev = RenderTexture.active;
            var tex = new Texture2D(W, H, TextureFormat.RGBA32, false);
            try
            {
                RenderTexture.active = rt;
                tex.ReadPixels(new Rect(0, 0, W, H), 0, 0, false);
                tex.Apply(false);
                string path = Path.Combine(_out, $"F45_tile_{name}.png");
                File.WriteAllBytes(path, tex.EncodeToPNG());
                Log($"picture {name} -> {path}");
                if (t != null) Read(tex.GetPixels32(), W, H, cam, c, name, t);
            }
            catch (Exception e) { Check($"{name}: picture", false, e.Message); }
            finally
            {
                RenderTexture.active = prev;
                cam.targetTexture = null;
                Destroy(go); rt.Release(); Destroy(rt); Destroy(tex);
            }
        }

        static (int x0, int y0, int x1, int y1) ScreenRect(Camera cam, Vector3[] corners, int W, int H)
        {
            float x0 = float.MaxValue, y0 = float.MaxValue, x1 = float.MinValue, y1 = float.MinValue;
            foreach (var p in corners)
            {
                var s = cam.WorldToScreenPoint(p);
                x0 = Mathf.Min(x0, s.x); y0 = Mathf.Min(y0, s.y); x1 = Mathf.Max(x1, s.x); y1 = Mathf.Max(y1, s.y);
            }
            return (Mathf.Clamp(Mathf.RoundToInt(x0), 0, W - 1), Mathf.Clamp(Mathf.RoundToInt(y0), 0, H - 1),
                    Mathf.Clamp(Mathf.RoundToInt(x1), 0, W - 1), Mathf.Clamp(Mathf.RoundToInt(y1), 0, H - 1));
        }

        /// <summary>by picture: the backing is the tile's most common shade (the median), letters are pixels well above
        /// it. Both texts must have letters in their boxes, none in a band along the tile's left, right, and top edges
        /// (the bar's rows left out), and (4.3.1) the letters must stand out: the backing dark, the title's brightest
        /// letters near white, the text's clearly lighter than the backing. A light backing (the first game run's gray
        /// gradient) fails the contrast check, and letters cut at the edges fail the edge check.</summary>
        void Read(Color32[] px, int W, int H, Camera cam, Vector3[] tileCorners, string name, BuildingTile.Tile t)
        {
            double L(int x, int y) { var q = px[y * W + x]; return 0.2126 * q.r + 0.7152 * q.g + 0.0722 * q.b; }
            var tile = ScreenRect(cam, tileCorners, W, H);
            int barTop = tile.y0;
            if (t.Bar != null && t.Bar.activeInHierarchy)
            {
                var bc = new Vector3[4]; ((RectTransform)t.Bar.transform).GetWorldCorners(bc);
                barTop = ScreenRect(cam, bc, W, H).y1 + 2;
            }
            var all = new List<double>();
            for (int y = System.Math.Max(tile.y0, barTop); y <= tile.y1; y += 2) for (int x = tile.x0; x <= tile.x1; x += 2) all.Add(L(x, y));
            all.Sort();
            double backing = all.Count > 0 ? all[all.Count / 2] : 255, letter = backing + 90;
            (int count, double top) Box(TMP_Text txt)
            {
                if (txt == null) return (-1, 0);
                var wc = new Vector3[4]; txt.rectTransform.GetWorldCorners(wc);
                var r = ScreenRect(cam, wc, W, H);
                var lit = new List<double>();
                for (int y = System.Math.Max(r.y0, barTop); y <= r.y1; y++) for (int x = r.x0; x <= r.x1; x++) { double l = L(x, y); if (l > letter) lit.Add(l); }
                lit.Sort();
                return (lit.Count, lit.Count > 0 ? lit[(int)(lit.Count * 0.9)] : 0);
            }
            int band = System.Math.Max(2, (tile.x1 - tile.x0) / 100), atEdge = 0;
            for (int y = System.Math.Max(tile.y0, barTop); y <= tile.y1; y++)
                for (int x = tile.x0; x <= tile.x1; x++)
                {
                    bool edge = x - tile.x0 < band || tile.x1 - x < band || tile.y1 - y < band;
                    if (edge && L(x, y) > letter) atEdge++;
                }
            var (tl, tTop) = Box(t.Title ?? t.Overlay);
            var (dl, dTop) = t.Desc != null ? Box(t.Desc) : (0, 0.0);
            // 4.3.1: the bar by picture (the third game run had it as a value only): its rows inside the tile, the track
            // seen, and the share of the light fill along its middle row as the value says
            if (t.Bar != null && t.Bar.activeInHierarchy && t.Fill != null)
            {
                var bc = new Vector3[4]; ((RectTransform)t.Bar.transform).GetWorldCorners(bc);
                var br = ScreenRect(cam, bc, W, H);
                bool inTile = br.y0 >= tile.y0 - 1 && br.y1 <= tile.y1 + 1 && br.y1 > br.y0 && br.x1 > br.x0;
                int row = (br.y0 + br.y1) / 2, fill = 0, track = 0, cols = br.x1 - br.x0 + 1;
                // the fourth game run: the fill draws near 127/255 and the track near 62 on a backing near 40 (the panel's
                // canvas shades them), so a fixed 170 never saw the fill. Both are read against the backing: the fill more
                // than 50 above it, the track between 10 and 50 above
                for (int x = br.x0; x <= br.x1; x++)
                {
                    double l = L(x, row);
                    if (l > backing + 50) fill++;
                    else if (l > backing + 10) track++;
                }
                float want = t.Fill.anchorMax.x, seen = cols > 0 ? fill / (float)cols : 0f;
                lastBar = inTile ? seen : -1f;
                Check($"{name}: by picture, the progress bar along the tile's bottom, its light part as long as the progress",
                      inTile && Mathf.Abs(seen - want) <= 0.05f && (want >= 0.97f || track > 0),
                      $"bar rows {br.y0} to {br.y1} from the picture's bottom in the tile's {tile.y0} to {tile.y1} ({(inTile ? "inside" : "outside")}), light part {seen:0.00} of its length (the value {want:0.00}), track pixels {track}, backing {backing:F0}/255");
            }
            else lastBar = -1f;
            Check($"{name}: by picture, title and text drawn, no letter at the tile's edges",
                  tl > 40 && (t.Desc == null || dl > 40) && atEdge == 0,
                  $"letter pixels (over {letter:F0}/255): title {tl}, text {dl}, at the edges {atEdge}; tile {tile.x1 - tile.x0 + 1}x{tile.y1 - tile.y0 + 1} px of {W}x{H}");
            Check($"{name}: by picture, the letters stand out from a dark backing",
                  backing <= 60 && tTop >= 200 && (t.Desc == null || dTop >= backing + 110),
                  $"backing {backing:F0}/255 (at most 60), title letters {tTop:F0} (at least 200), text letters {dTop:F0} (at least {backing + 110:F0})");
        }
    }
}
