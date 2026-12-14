// Self-test of the clay thrower (H3VR's ThingFlinger), stage "clay thrower checks". Every panel control is operated
// the way H3VR2's hand ray operates a world panel: a ray through the canvas's TrackedDeviceGraphicRaycaster (XRI), then
// the pointer enter / down / up / click / exit events the input module sends (ExecuteEvents), never the handler directly.
// All waits are in game time with real-time limits (the game pauses when its window loses focus).
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.XR.Interaction.Toolkit.UI;

namespace Friendly45Range
{
    public partial class Autotest
    {
        EventSystem testEvents;
        GameObject testEventsGo;

        IEnumerator WaitGame(float seconds, float realLimit = 30f)
        {
            float g0 = Time.time, r0 = Time.realtimeSinceStartup;
            while (Time.time - g0 < seconds && Time.realtimeSinceStartup - r0 < realLimit) yield return null;
        }

        void EnsureTestEvents()
        {
            if (testEvents != null) return;
            testEvents = EventSystem.current != null ? EventSystem.current : FindAnyObjectByType<EventSystem>(FindObjectsInactive.Include);
            if (testEvents == null) { testEventsGo = new GameObject("F45 autotest event system"); testEvents = testEventsGo.AddComponent<EventSystem>(); }
        }

        /// <summary>the UI ray's hits on the panel through a world point (from 0.4 m in front), topmost first: XRI's
        /// TrackedDeviceGraphicRaycaster, ordered as the EventSystem orders one canvas's hits (depth, then XRI's own order)</summary>
        List<RaycastResult> RayAt(F45Flinger f, Vector3 point, out TrackedDeviceEventData ed)
        {
            EnsureTestEvents();
            var fwd = f.Canvas.transform.forward;
            ed = new TrackedDeviceEventData(testEvents) { rayPoints = new List<Vector3> { point - fwd * 0.4f, point + fwd * 0.4f }, layerMask = ~0 };
            ed.pointerId = 77;
            var results = new List<RaycastResult>();
            var tdr = f.Canvas.GetComponent<TrackedDeviceGraphicRaycaster>();
            if (tdr == null) return results;
            tdr.Raycast(ed, results);
            // stable: equal depths keep XRI's order (its index), as EventSystem's comparer does
            results = results.OrderByDescending(r => r.depth).ThenBy(r => r.index).ToList();
            return results;
        }

        /// <summary>a button's own UI raycast targets (its graphic and its child images) that are shown</summary>
        static List<UnityEngine.UI.Graphic> OwnGraphics(F45PanelButton pb) =>
            pb.GetComponentsInChildren<UnityEngine.UI.Graphic>(false).Where(g => g.raycastTarget && g.enabled
                && ExecuteEvents.GetEventHandler<IPointerClickHandler>(g.gameObject) == pb.gameObject).ToList();

        /// <summary>true when the canvas has drawn every graphic of the button: XRI's raycaster skips a graphic whose depth
        /// is -1 ("not processed by the canvas"), which is every graphic shown since the canvas last drew</summary>
        static bool Drawn(F45PanelButton pb) => pb != null && pb.gameObject.activeInHierarchy && OwnGraphics(pb).All(g => g.depth != -1);

        /// <summary>the five test points of a button, in world space: the center and four corners inset 15 % of the button's
        /// visible area (the union of its own graphics' rects, i.e. its text and its Backing image)</summary>
        static List<(string name, Vector3 p)> ButtonPoints(F45Flinger f, F45PanelButton pb)
        {
            var crt = (RectTransform)f.Canvas.transform;
            float x0 = float.MaxValue, y0 = float.MaxValue, x1 = float.MinValue, y1 = float.MinValue;
            var wc = new Vector3[4];
            foreach (var g in OwnGraphics(pb))
            {
                g.rectTransform.GetWorldCorners(wc);
                foreach (var w in wc) { var l = crt.InverseTransformPoint(w); x0 = Mathf.Min(x0, l.x); y0 = Mathf.Min(y0, l.y); x1 = Mathf.Max(x1, l.x); y1 = Mathf.Max(y1, l.y); }
            }
            if (x0 > x1) { var rt = (RectTransform)pb.transform; return new List<(string, Vector3)> { ("center", rt.TransformPoint(rt.rect.center)) }; }
            float ix = (x1 - x0) * 0.15f, iy = (y1 - y0) * 0.15f;
            Vector3 W(float x, float y) => crt.TransformPoint(new Vector3(x, y, 0f));
            return new List<(string, Vector3)>
            {
                ("center", W((x0 + x1) * 0.5f, (y0 + y1) * 0.5f)), ("lower left", W(x0 + ix, y0 + iy)), ("lower right", W(x1 - ix, y0 + iy)),
                ("upper left", W(x0 + ix, y1 - iy)), ("upper right", W(x1 - ix, y1 - iy)),
            };
        }

        /// <summary>wait (game time with a real-time limit) until no program runs (when asked) and the canvas has drawn every
        /// shown button; returns what had to be waited for ("" when nothing), for the check's line</summary>
        string readyNote = "";
        IEnumerator WaitReady(F45Flinger f, bool idle)
        {
            float g0 = Time.time, r0 = Time.realtimeSinceStartup;
            bool waitedRun = false;
            if (idle) while (f.Running && Time.realtimeSinceStartup - r0 < 30f) { waitedRun = true; yield return null; }
            float runFor = Time.time - g0;
            int frames = 0;
            while (f.Buttons.Any(b => b != null && b.gameObject.activeInHierarchy && !Drawn(b)) && frames < 120 && Time.realtimeSinceStartup - r0 < 35f) { frames++; yield return null; }
            var parts = new List<string>();
            if (waitedRun) parts.Add($"waited {runFor:F2} s for the running program to end before pressing (H3VR hides START and the settings while one runs){(f.Running ? "; it was STILL running" : "")}");
            if (frames > 0) parts.Add($"waited {frames} frame(s) for the canvas to draw buttons shown since its last draw (XRI does not raycast an undrawn graphic)");
            readyNote = parts.Count == 0 ? "" : " [" + string.Join("; ", parts) + "]";
        }

        /// <summary>press a panel button as the game's UI ray would: ray-cast the canvas with XRI's tracked-device raycaster
        /// from 0.4 m in front of the button's center, take the top graphic, and send the input module's events</summary>
        bool PressUi(F45Flinger f, F45PanelButton pb, out string why)
        {
            why = "";
            if (pb == null || !pb.gameObject.activeInHierarchy) { why = "button not shown"; return false; }
            if (f.Canvas.GetComponent<TrackedDeviceGraphicRaycaster>() == null) { why = "no TrackedDeviceGraphicRaycaster on the canvas"; return false; }
            var rt = (RectTransform)pb.transform;
            var results = RayAt(f, rt.TransformPoint(rt.rect.center), out var ed);
            if (results.Count == 0) { why = "the ray hit nothing on the panel"; return false; }
            var hit = results[0];
            var handler = ExecuteEvents.GetEventHandler<IPointerClickHandler>(hit.gameObject);
            if (handler != pb.gameObject)
            {
                why = $"the ray's top hit {hit.gameObject.name} belongs to {(handler != null ? handler.name : "nothing")}" + (Drawn(pb) ? "" : " (the button was shown since the canvas last drew: not raycast yet)");
                return false;
            }
            ed.pointerCurrentRaycast = hit; ed.pointerPressRaycast = hit; ed.position = hit.screenPosition;
            var top = f.Canvas.transform;
            for (var t = hit.gameObject.transform; t != null; t = t == top ? null : t.parent) ExecuteEvents.Execute(t.gameObject, ed, ExecuteEvents.pointerEnterHandler);
            ed.eligibleForClick = true; ed.pressPosition = ed.position;
            var down = ExecuteEvents.ExecuteHierarchy(hit.gameObject, ed, ExecuteEvents.pointerDownHandler) ?? handler;
            ed.pointerPress = down; ed.rawPointerPress = hit.gameObject;
            ExecuteEvents.Execute(down, ed, ExecuteEvents.pointerUpHandler);
            if (ExecuteEvents.GetEventHandler<IPointerClickHandler>(hit.gameObject) == down) ExecuteEvents.Execute(down, ed, ExecuteEvents.pointerClickHandler);
            for (var t = hit.gameObject.transform; t != null; t = t == top ? null : t.parent) ExecuteEvents.Execute(t.gameObject, ed, ExecuteEvents.pointerExitHandler);
            why = "via " + hit.gameObject.name;
            return true;
        }

        /// <summary>wait (game time, real-time limit) until the thrower's program is over: H3VR hides START and the settings meanwhile</summary>
        IEnumerator WaitIdle(F45Flinger f)
        {
            float r0 = Time.realtimeSinceStartup;
            while (f.Running && Time.realtimeSinceStartup - r0 < 30f) yield return null;
        }

        /// <summary>the click handler of the topmost graphic the UI ray hits over a button's center (no events sent)</summary>
        GameObject TopHandler(F45Flinger f, F45PanelButton pb, out string hit)
        {
            hit = "nothing";
            if (pb == null || !pb.gameObject.activeInHierarchy) { hit = "not shown"; return null; }
            var rt = (RectTransform)pb.transform;
            return TopHandlerAt(f, rt.TransformPoint(rt.rect.center), out hit);
        }

        GameObject TopHandlerAt(F45Flinger f, Vector3 point, out string hit)
        {
            hit = "nothing";
            var results = RayAt(f, point, out _);
            if (results.Count == 0) return null;
            hit = results[0].gameObject.name + " (" + string.Join(" < ", ParentNames(results[0].gameObject.transform, f.Canvas.transform)) + $"; depth {results[0].depth})";
            return ExecuteEvents.GetEventHandler<IPointerClickHandler>(results[0].gameObject);
        }

        static IEnumerable<string> ParentNames(Transform t, Transform top)
        {
            for (var p = t.parent; p != null && p != top; p = p.parent) yield return p.name;
        }

        /// <summary>every shown button: the UI ray's topmost graphic at its center and at four inset corners must belong to it;
        /// and no shown graphic without a click handler other than the panel's backing may be a raycast target</summary>
        int TopHitProblems(F45Flinger f, out string detail)
        {
            int bad = 0, n = 0, points = 0; var sb = new System.Text.StringBuilder();
            foreach (var pb in f.Buttons)
            {
                if (pb == null || !pb.gameObject.activeInHierarchy) continue;
                n++;
                foreach (var (pn, p) in ButtonPoints(f, pb))
                {
                    points++;
                    var h = TopHandlerAt(f, p, out var hit);
                    if (h != pb.gameObject) { bad++; sb.Append($"{pb.name} ({pb.transform.parent?.name}) {pn}: top hit {hit} -> {(h != null ? h.name : "no handler")}{(Drawn(pb) ? "" : " [not drawn yet]")}; "); }
                }
            }
            var stray = f.Canvas.GetComponentsInChildren<UnityEngine.UI.Graphic>(false)
                .Where(g => g.raycastTarget && g.enabled && g != f.PanelBacking && ExecuteEvents.GetEventHandler<IPointerClickHandler>(g.gameObject) == null)
                .Select(g => g.name + " (" + string.Join(" < ", ParentNames(g.transform, f.Canvas.transform)) + ")").ToList();
            detail = $"{n} buttons shown, {points} points (center and 4 inset corners each), {bad} not on top" + (bad > 0 ? ": " + sb : " (each button's own graphics are the top hit; 'Backing' is the button's own child image)")
                   + $"; raycast targets without a handler besides the panel backing: {(stray.Count == 0 ? "none" : string.Join(", ", stray))}";
            return bad + stray.Count + (n == 0 ? 1 : 0);
        }

        /// <summary>one row of the panel as the UI raycaster sees it: every graphic with its sibling path, raycast flag,
        /// canvas depth, rect (canvas units), and the button it belongs to</summary>
        static string PanelDump(F45Flinger f, string row)
        {
            var crt = (RectTransform)f.Canvas.transform;
            var t = crt.Find(row);
            if (t == null) return row + ": not found";
            var sb = new System.Text.StringBuilder(row + ":");
            var wc = new Vector3[4];
            foreach (var g in t.GetComponentsInChildren<UnityEngine.UI.Graphic>(true))
            {
                var sib = new List<int>();
                for (var p = g.transform; p != null && p != crt; p = p.parent) sib.Insert(0, p.GetSiblingIndex());
                g.rectTransform.GetWorldCorners(wc);
                var a = crt.InverseTransformPoint(wc[0]); var c = crt.InverseTransformPoint(wc[2]);
                var owner = ExecuteEvents.GetEventHandler<IPointerClickHandler>(g.gameObject);
                sb.Append($" | {string.Join("/", ParentNames(g.transform, crt).Reverse())}/{g.name} [{string.Join(".", sib)}] {g.GetType().Name} shown {g.gameObject.activeInHierarchy} raycast {g.raycastTarget} depth {g.depth} rect ({a.x:F0}, {a.y:F0})..({c.x:F0}, {c.y:F0}) button {(owner != null ? owner.name : "none")}");
            }
            return sb.ToString();
        }

        IEnumerator FlingerChecks(LevelBuilder b)
        {
            var f = b.Flinger;
            var info = Plugin.Scene.breakables?.flinger;
            Log("clay thrower: " + b.FlingerNotes);
            Check("clay thrower built with its panel", f != null && f.Canvas != null && info != null,
                  f == null ? "no thrower (" + b.FlingerNotes + ")" : $"canvas {(f.Canvas != null ? "yes" : "no")}, {f.Buttons.Count} buttons, {f.Sets.Count} button sets");
            if (f == null || f.Canvas == null || info == null) { try { if (testEventsGo != null) Destroy(testEventsGo); } catch (Exception) { } yield break; }
            var cv = f.Canvas;
            // ---- the panel: H3VR2's world-panel components, every control of H3VR's panel
            {
                bool comps = cv.GetComponent<TrackedDeviceGraphicRaycaster>() != null && cv.GetComponent<UnityEngine.UI.GraphicRaycaster>() != null && cv.GetComponent<UiInteractorsVisibility>() != null && cv.renderMode == RenderMode.WorldSpace;
                int wantButtons = info.nodes.Count(n => n.button != null);
                var perSet = f.Sets.ToDictionary(kv => kv.Key, kv => kv.Value.Buttons.Count(x => x != null));
                bool setsOk = perSet.Count == 7 && perSet.All(kv => info.values.TryGetValue(kv.Key.Substring(4), out var vals) && vals.Length == kv.Value);
                Check("thrower panel has every H3VR control", comps && f.Buttons.Count == wantButtons && setsOk && f.BtnStart != null && f.BtnStartNow != null && f.BtnStop != null && f.BtnClear != null && f.Settings != null && f.Label != null,
                      $"world canvas with GraphicRaycaster + TrackedDeviceGraphicRaycaster + UiInteractorsVisibility: {comps} (layer {cv.gameObject.layer}); {f.Buttons.Count} of {wantButtons} buttons; sets {string.Join(", ", perSet.Select(kv => kv.Key + " " + kv.Value))}; {FlingerPanel.Notes}");
                bool startState = !f.HasScanned && f.Settings.activeSelf && !f.BtnStart.activeSelf && !f.BtnStartNow.activeSelf && !f.BtnStop.activeSelf && f.BtnClear.activeSelf && f.Label.text == "";
                Check("thrower starts as in H3VR (vault settings, nothing scanned)", startState && f.ElevationIdx == 3 && f.VelocityIdx == 3 && f.SpreadIdx == 3 && f.AutoDeleteIdx == 4 && f.ProgramLengthIdx == 3 && f.WaveSizeIdx == 0 && f.TimeBetweenIdx == 2,
                      $"indices elevation {f.ElevationIdx} velocity {f.VelocityIdx} spread {f.SpreadIdx} delete {f.AutoDeleteIdx} length {f.ProgramLengthIdx} wave {f.WaveSizeIdx} between {f.TimeBetweenIdx}; start/stop shown {f.BtnStart.activeSelf}/{f.BtnStop.activeSelf}, settings shown {f.Settings.activeSelf}, label '{f.Label.text}'");
                Check("barrel at the vault's elevation", Mathf.Abs(f.MuzzleElevation - f.Elevation) < 0.01f && Vector3.Angle(f.Muzzle.forward, f.transform.forward) > f.Elevation - 1f && Vector3.Angle(f.Muzzle.forward, f.transform.forward) < f.Elevation + 1f,
                      $"barrel {f.MuzzleElevation:F1} degrees (wanted {f.Elevation}), muzzle {Vector3.Angle(f.Muzzle.forward, f.transform.forward):F1} degrees above the thrower's forward");
                var grab = f.GetComponent<F45Grabbable>();
                Check("thrower is a loose, grabbable object (H3VR's vault flags)", grab != null && f.RB != null && !f.RB.isKinematic, $"grabbable {grab != null}, kinematic {f.RB?.isKinematic}");
            }
            var canvasCenter = cv.transform.TransformPoint(((RectTransform)cv.transform).rect.center);
            yield return StartCoroutine(Picture(b, "thrower_panel", canvasCenter - cv.transform.forward * 0.55f + Vector3.up * 0.02f, canvasCenter, 55f));
            yield return StartCoroutine(Picture(b, "thrower", f.transform.position + f.transform.TransformDirection(new Vector3(-1.2f, 1.4f, -1.8f)), f.transform.position + Vector3.up * 0.6f, 55f));
            F45PanelButton Btn(GameObject g) => g != null ? g.GetComponent<F45PanelButton>() : null;
            F45PanelButton Scan() => f.Buttons.FirstOrDefault(x => x.Calls.Any(c => c.method == "Button_ScanObject"));
            // ---- the UI ray over every shown button, state 1 of 3: nothing scanned
            yield return StartCoroutine(WaitReady(f, true));
            Check("every shown button is the top hit of the UI ray over it (nothing scanned)", TopHitProblems(f, out var tops0) == 0, tops0 + readyNote);
            // ---- scanning: an empty bed, then a clay pigeon
            {
                int beeps = f.Beeps;
                bool pressed = PressUi(f, Scan(), out var why);
                Check("SCAN OBJECT with an empty bed finds nothing", pressed && !f.HasScanned && !f.BtnStart.activeSelf && f.Beeps == beeps + 1,
                      $"pressed {pressed} ({why}); {f.LastEvent}; START shown {f.BtnStart.activeSelf}");
            }
            var pigeon = FindObjectsByType<F45Prop>(FindObjectsSortMode.None).FirstOrDefault(p => p.Id == "ClayPigeonSmall" && p.gameObject.activeInHierarchy && p.transform.parent == b.BodyRoot);
            if (pigeon == null) { Check("a clay pigeon scanned", false, "no whole clay pigeon left in the level"); yield break; }
            {
                var prb = pigeon.GetComponent<Rigidbody>();
                prb.position = f.ScanBed.position; prb.rotation = f.transform.rotation; prb.linearVelocity = Vector3.zero; prb.angularVelocity = Vector3.zero;
                pigeon.transform.SetPositionAndRotation(f.ScanBed.position, f.transform.rotation);
                Physics.SyncTransforms();
                bool pressed = PressUi(f, Scan(), out var why);
                Check("a clay pigeon on the bed is scanned (SCAN OBJECT through the UI ray)", pressed && f.HasScanned && f.ScannedPath == pigeon.Path && f.Label.text == "Scanned Object: " + pigeon.DisplayName && f.BtnStart.activeSelf && f.BtnStartNow.activeSelf && !f.BtnStop.activeSelf,
                      $"pressed {pressed} ({why}); {f.LastEvent}; label '{f.Label.text}'; START/START NOW/STOP shown {f.BtnStart.activeSelf}/{f.BtnStartNow.activeSelf}/{f.BtnStop.activeSelf}");
            }
            // state 2 of 3: scanned and idle (START and START NOW were shown by the scan; the canvas draws them at the frame's end)
            yield return StartCoroutine(WaitReady(f, true));
            Log("clay thrower panel as the UI raycaster sees it: " + PanelDump(f, "8_StartStop"));
            Log("clay thrower panel as the UI raycaster sees it: " + PanelDump(f, "Settings/2_LaunchElevation"));
            Check("every shown button is the top hit of the UI ray over it (scanned, idle)", TopHitProblems(f, out var tops) == 0, tops + readyNote);
            // ---- every value button of every set, through the UI ray; then this test's settings
            {
                var sb = new System.Text.StringBuilder(); bool all = true; int presses = 0;
                foreach (var kv in f.Sets)
                {
                    var set = kv.Value;
                    for (int i = 0; i < set.Buttons.Count; i++)
                    {
                        bool ok = PressUi(f, set.Buttons[i], out var why);
                        presses++;
                        int idx = Index(f, kv.Key);
                        bool lit = set.SelectedButton == i && set.Buttons[i].ColorUnselected == set.Selected;
                        if (!(ok && idx == i && lit)) { all = false; sb.Append($"{kv.Key}[{i}]: pressed {ok} ({why}), index {idx}, lit {lit}; "); }
                    }
                }
                Check("every value button of the panel works through the UI ray", all && presses == 48, $"{presses} presses; {(all ? "each set the value and lit its button" : sb.ToString())}");
            }
            var chooseFails = new List<string>();
            var waitNotes = new List<string>();
            bool Choose(string set, int i) { bool ok = PressUi(f, f.Sets[set].Buttons[i], out var w); if (!ok) chooseFails.Add($"{set}[{i}]: {w}{(f.Running ? " (a program was running)" : "")}"); return ok; }
            // settings are pressed only when no program runs and the canvas has drawn them (WaitReady says if it waited)
            IEnumerator Ready(string stage) { yield return StartCoroutine(WaitReady(f, true)); if (readyNote != "") waitNotes.Add(stage + readyNote); }
            // elevation 45, velocity 10, spread 0, auto delete 3 s, one wave of two
            yield return StartCoroutine(Ready("before the START NOW settings"));
            Choose("OBS_LaunchElevation", 3); Choose("OBS_LaunchVelocity", 3); Choose("OBS_LaunchSpread", 0); Choose("OBS_AutoDelete", 2);
            Choose("OBS_ProgramLength", 1); Choose("OBS_WaveSize", 1); Choose("OBS_TimeBetweenWaves", 0);
            yield return StartCoroutine(WaitGame(1.2f));       // the barrel swings back to 45 at 90 degrees a second
            // ---- START NOW: two throws 0.2 s apart, the program then ends
            {
                int thrown0 = f.Thrown;
                bool pressed = PressUi(f, Btn(f.BtnStartNow), out var why);
                bool running = f.Running && f.BtnStop.activeSelf && !f.Settings.activeSelf;
                // STOP was shown by the press: it is tested once the canvas has drawn it (one frame), while the program runs
                bool stopTop = false; string stopHit = "not tested (the program ended before the canvas drew STOP)"; int stopFrames = 0;
                var times = new List<float>(); float g0 = Time.time, r0 = Time.realtimeSinceStartup; int seen = f.Thrown;
                GameObject first = null, second = null; Vector3 v1 = Vector3.zero, muzzleFwd = f.Muzzle.forward;
                float speed1 = 0f; bool shot = false, inBox = false; F45Shatter shotSh = null; string flight = "";
                var del = FindAnyObjectByType<Footlong.Ballistics.Content.GlobalProjectileDelete>();
                bool haveBox = LevelBuilder.ReadProjectileBounds(del, out var box);
                while (Time.time - g0 < 1.5f && Time.realtimeSinceStartup - r0 < 30f)
                {
                    if (!stopTop && stopHit.StartsWith("not tested") && f.Running)
                    {
                        if (Drawn(Btn(f.BtnStop)))
                        {
                            var bad = ButtonPoints(f, Btn(f.BtnStop)).Select(pt => (pt.name, h: TopHandlerAt(f, pt.p, out var hs), hs)).Where(x => x.h != f.BtnStop).ToList();
                            stopTop = bad.Count == 0;
                            stopHit = (stopTop ? "center and 4 corners" : string.Join(", ", bad.Select(x => x.name + ": " + x.hs))) + $", after {stopFrames} frame(s)";
                        }
                        else stopFrames++;
                    }
                    if (f.Thrown != seen)
                    {
                        seen = f.Thrown; times.Add(Time.time - g0);
                        if (first == null) { first = f.LastThrown; var rb = first != null ? first.GetComponent<Rigidbody>() : null; v1 = rb != null ? rb.linearVelocity : Vector3.zero; speed1 = v1.magnitude; }
                        else if (second == null) second = f.LastThrown;
                    }
                    // the first one shot in the air 0.15 s after it left (a .45 ACP ball round through the game's hit call)
                    if (!shot && first != null && times.Count > 0 && Time.time - g0 > times[0] + 0.15f)
                    {
                        shot = true;
                        shotSh = first.GetComponent<F45Shatter>();
                        flight = $"at {first.transform.position} ({Vector3.Distance(first.transform.position, f.Muzzle.position):F2} m from the muzzle)";
                        inBox = haveBox && box.Contains(first.transform.position);
                        var col = first.GetComponentsInChildren<Collider>(false).FirstOrDefault(c => c.GetComponent<F45HitRelay>() != null);
                        if (col != null) Shoot(col, col.bounds.center + Vector3.Cross(v1.normalized, Vector3.up) * 3f, 0.0149f, 253f);
                    }
                    yield return null;
                }
                float gap = times.Count >= 2 ? times[1] - times[0] : -1f;
                Check("START NOW (UI ray): one wave of two throws, 0.2 s apart, then the program ends", pressed && running && stopTop && f.Thrown - thrown0 == 2 && gap > 0.17f && gap < 0.3f && !f.Running && f.BtnStartNow.activeSelf && f.Settings.activeSelf,
                      $"pressed {pressed} ({why}), running {running}, STOP the top hit while running {stopTop} ({stopHit}); throws {f.Thrown - thrown0} at {string.Join(", ", times.Select(t => t.ToString("F2")))} s (H3VR: 0.1 s, then 0.2 s apart); program running now {f.Running}");
                float ang = Vector3.Angle(v1, muzzleFwd);
                float up = 90f - Vector3.Angle(v1, f.transform.up);
                Check("a throw leaves along the muzzle at H3VR's speed (10 m/s, 45 degrees, spread 0)", first != null && Mathf.Abs(speed1 - 10f) < 0.05f && ang < 0.5f && Mathf.Abs(up - 45f) < 1f,
                      $"{(first != null ? first.name : "nothing thrown")}: {speed1:F2} m/s, {ang:F2} degrees from the muzzle's forward, {up:F1} degrees above the thrower's horizontal");
                Check("a thrown clay pigeon shot in the air breaks", shotSh != null && shotSh.Shattered && shotSh.Shards.Count > 0,
                      $"{flight}; inside the bullet box {inBox}; shattered {shotSh?.Shattered}, {shotSh?.Shards.Count} shards; relay {F45HitRelay.Last}");
                // ---- the second one, left alone: lands (and breaks only by H3VR's collision rule), gone at auto delete (3 s).
                // Its state is read every frame (a destroyed Unity object compares equal to null, its fields stay readable).
                var sh2 = second != null ? second.GetComponent<F45Shatter>() : null;
                var rb2 = second != null ? second.GetComponent<Rigidbody>() : null;
                var objs2 = f.Spawned.FirstOrDefault(x => x.Root == second)?.Objects ?? new List<GameObject>();
                string path = ""; float t2 = Time.time, r2 = Time.realtimeSinceStartup, lastLog = -1f; bool alive1s = false;
                bool broke = false, rested = false; float brokeAt = -1f, restAt = -1f; Vector3 lastPos = Vector3.zero; string coll = null;
                while (Time.time - t2 < 3.5f && Time.realtimeSinceStartup - r2 < 40f)
                {
                    float gt = Time.time - t2;
                    if (second != null && rb2 != null)
                    {
                        lastPos = rb2.position;
                        if (!broke && (object)sh2 != null && sh2.Shattered) { broke = true; brokeAt = gt; }
                        if (!broke && gt > 0.5f && rb2.linearVelocity.magnitude < 0.3f && !rested) { rested = true; restAt = gt; }
                        if (gt - lastLog >= 0.25f) { lastLog = gt; path += $"{gt:F2}s y {rb2.position.y:F2} v {rb2.linearVelocity.magnitude:F1}{(broke ? " broken" : "")}; "; }
                    }
                    if ((object)sh2 != null && sh2.LastCollision != null) coll = sh2.LastCollision;
                    if (gt > 1f && !alive1s) alive1s = second != null;
                    yield return null;
                }
                bool gone = second == null && objs2.All(o => o == null);
                var ground = OnGround(b, lastPos.x, lastPos.z);
                bool landed = broke ? coll != null : rested && Mathf.Abs(lastPos.y - ground.y) < 0.2f;
                Check("a thrown pigeon left alone lands as H3VR's rule says and is deleted after 3 s", (object)sh2 != null && alive1s && landed && gone && f.Spawned.Count == 0,
                      $"{(broke ? $"broke at {brokeAt:F2} s by collision ({coll})" : rested ? $"came to rest at {restAt:F2} s, whole ({coll ?? "no damaging collision"})" : "neither broke nor came to rest")}; last position {lastPos}, level ground there y {ground.y:F2}; alive after 1 s {alive1s}; all {objs2.Count} objects (shards too) gone {gone}; live copies now {f.Spawned.Count}; path {path}");
            }
            // ---- a pigeon in flight, pictured from the side
            yield return StartCoroutine(Ready("before the flight picture's settings"));
            {
                Choose("OBS_ProgramLength", 1); Choose("OBS_WaveSize", 0);
                int n0 = f.Thrown;
                if (!PressUi(f, Btn(f.BtnStartNow), out var wp)) chooseFails.Add("START NOW for the flight picture: " + wp);
                float g0 = Time.time, r0 = Time.realtimeSinceStartup;
                while (f.Thrown == n0 && Time.time - g0 < 1f && Time.realtimeSinceStartup - r0 < 10f) yield return null;
                yield return StartCoroutine(WaitGame(0.12f, 5f));
                var p = f.LastThrown != null ? f.LastThrown.transform.position : f.Muzzle.position;
                var side = Vector3.Cross(f.LastLaunchVelocity.normalized, Vector3.up).normalized;
                yield return StartCoroutine(Picture(b, "thrower_pigeon_flight", p + side * 3f + Vector3.up * 0.3f - f.LastLaunchVelocity.normalized * 0.5f, p + f.LastLaunchVelocity * 0.03f, 50f));
                Log($"pigeon in flight at {p} (velocity {f.LastLaunchVelocity}); live copies {f.Spawned.Count}");
            }
            // ---- START (5-10 s delay): running, first throw not before 5 s; STOP ends it (after the picture's program ended:
            // START and the settings are hidden while a program runs, as in H3VR)
            yield return StartCoroutine(WaitReady(f, true));
            {
                string wait1 = readyNote;
                int n0 = f.Thrown;
                bool p1 = PressUi(f, Btn(f.BtnStart), out var w1);
                float delay = f.TimeLeft;
                // state 3 of 3: a program running (STOP shown, START and the settings hidden), once the canvas has drawn it
                yield return StartCoroutine(WaitReady(f, false));
                string wait2 = readyNote;
                string tops3 = "";
                bool runTop = f.Running && TopHitProblems(f, out tops3) == 0;
                Check("every shown button is the top hit of the UI ray over it (program running)", runTop, (f.Running ? tops3 : "no program running") + wait2);
                yield return StartCoroutine(WaitGame(0.5f));
                bool p2 = PressUi(f, Btn(f.BtnStop), out var w2);
                // after STOP, START is shown again and must be clickable once drawn
                yield return StartCoroutine(WaitReady(f, true));
                bool startTop = TopHandler(f, Btn(f.BtnStart), out var startHit) == f.BtnStart;
                Check("START waits 5-10 s; STOP ends the program (UI ray)", p1 && delay >= 5f && delay <= 10f && p2 && !f.Running && f.Thrown == n0 && f.BtnStart.activeSelf && !f.BtnStop.activeSelf && startTop,
                      $"start {p1} ({w1}) with a {delay:F2} s delay{wait1}, stop {p2} ({w2}); running {f.Running}, throws {f.Thrown - n0}; START the top hit again after STOP {startTop} ({startHit}){readyNote}");
            }
            // ---- automatic mode: infinite program, waves of one, 1 s apart -> a throw every 1.2 s (0.2 s + 1 s), until STOP
            yield return StartCoroutine(Ready("before the automatic mode's settings"));
            {
                Choose("OBS_ProgramLength", 0); Choose("OBS_WaveSize", 0); Choose("OBS_TimeBetweenWaves", 0); Choose("OBS_AutoDelete", 0);
                int n0 = f.Thrown;
                if (!PressUi(f, Btn(f.BtnStartNow), out var wa)) chooseFails.Add("START NOW for automatic mode: " + wa);
                var times = new List<float>(); float g0 = Time.time, r0 = Time.realtimeSinceStartup; int seen = f.Thrown;
                while (Time.time - g0 < 5.2f && Time.realtimeSinceStartup - r0 < 40f)
                {
                    if (f.Thrown != seen) { seen = f.Thrown; times.Add(Time.time - g0); }
                    yield return null;
                }
                bool stop = PressUi(f, Btn(f.BtnStop), out var ws);
                int atStop = f.Thrown;
                yield return StartCoroutine(WaitGame(2f));
                var gaps = new List<float>(); for (int i = 1; i < times.Count; i++) gaps.Add(times[i] - times[i - 1]);
                bool even = gaps.Count >= 3 && gaps.All(g => g > 1.15f && g < 1.45f);
                Check("automatic mode throws every 1.2 s (H3VR: 0.2 s + 1 s between waves) and stops on STOP", even && stop && !f.Running && f.Thrown == atStop,
                      $"throws at {string.Join(", ", times.Select(t => t.ToString("F2")))} s (gaps {string.Join(", ", gaps.Select(g => g.ToString("F2")))}); stop {stop} ({ws}); throws after STOP {f.Thrown - atStop}; auto delete 1 s: live copies {f.Spawned.Count}");
            }
            // ---- a moved thrower throws from where it stands now
            yield return StartCoroutine(Ready("before the turned thrower's settings"));
            {
                var rb = f.RB;
                var p0 = rb.position; var q0 = rb.rotation;
                var q1 = Quaternion.AngleAxis(90f, Vector3.up) * q0;
                rb.isKinematic = true; rb.position = p0; rb.rotation = q1; f.transform.SetPositionAndRotation(p0, q1);
                Physics.SyncTransforms();
                Choose("OBS_ProgramLength", 1); Choose("OBS_WaveSize", 0); Choose("OBS_AutoDelete", 1);
                int n0 = f.Thrown;
                if (!PressUi(f, Btn(f.BtnStartNow), out var wt)) chooseFails.Add("START NOW for the turned thrower: " + wt);
                float g0 = Time.time, r0 = Time.realtimeSinceStartup;
                while (f.Thrown == n0 && Time.time - g0 < 1.5f && Time.realtimeSinceStartup - r0 < 10f) yield return null;
                var v = f.LastLaunchVelocity; var hv = new Vector3(v.x, 0, v.z); var tf = f.transform.forward; tf.y = 0;
                float yawErr = Vector3.Angle(hv, tf), muzzleErr = Vector3.Angle(v, f.Muzzle.forward);
                Check("a turned thrower throws along its own muzzle", f.Thrown > n0 && yawErr < 1f && muzzleErr < 0.5f,
                      $"thrower turned 90 degrees; launch {yawErr:F2} degrees from its forward (horizontal), {muzzleErr:F2} from the muzzle");
                rb.position = p0; rb.rotation = q0; f.transform.SetPositionAndRotation(p0, q0); rb.isKinematic = false;
                Physics.SyncTransforms();
            }
            // ---- CLEAR TARGETS: every live copy gone at once
            yield return StartCoroutine(Ready("before CLEAR TARGETS' settings"));
            {
                Choose("OBS_ProgramLength", 1); Choose("OBS_WaveSize", 2); Choose("OBS_AutoDelete", 6);
                bool sn = PressUi(f, Btn(f.BtnStartNow), out var wsn);
                if (!sn) chooseFails.Add("START NOW before CLEAR TARGETS: " + wsn);
                yield return StartCoroutine(WaitGame(0.9f));
                var live = f.Spawned.SelectMany(x => x.Objects).ToList();
                int before = f.Spawned.Count;
                bool p = PressUi(f, Btn(f.BtnClear), out var w);
                yield return null;
                int left = live.Count(o => o != null);
                int underRoot = b.ThrownRoot.GetComponentsInChildren<F45Prop>(true).Length;
                Check("CLEAR TARGETS removes every thrown copy (UI ray)", p && before >= 3 && f.Spawned.Count == 0 && left == 0 && chooseFails.Count == 0,
                      $"CLEAR TARGETS pressed {p} ({w}) after START NOW pressed {sn} ({wsn}); {before} copies with {live.Count} objects before, {left} objects left, {underRoot} thrown props under the level; totals: thrown {f.Thrown}, auto-deleted {f.Deleted}, cleared {f.Cleared}, over the cap {f.CapDeleted}; settings and START NOW presses that failed in this stage: {(chooseFails.Count == 0 ? "none" : string.Join("; ", chooseFails))}; waits before settings presses: {(waitNotes.Count == 0 ? "none needed" : string.Join("; ", waitNotes))}");
            }
            // the vault's settings back (as H3VR would have them after these presses: the last ones stay, as in H3VR)
            Log($"clay thrower: {F45PanelButton.Clicks} clicks, {F45PanelButton.Hovers} hovers through the UI path; beeps {f.Beeps}; hover sound {(F45PanelButton.HasHoverSound ? "the game's" : "none")}");
            if (testEventsGo != null) Destroy(testEventsGo);
        }

        static int Index(F45Flinger f, string set)
        {
            switch (set)
            {
                case "OBS_LaunchElevation": return f.ElevationIdx;
                case "OBS_LaunchVelocity": return f.VelocityIdx;
                case "OBS_LaunchSpread": return f.SpreadIdx;
                case "OBS_AutoDelete": return f.AutoDeleteIdx;
                case "OBS_ProgramLength": return f.ProgramLengthIdx;
                case "OBS_WaveSize": return f.WaveSizeIdx;
                case "OBS_TimeBetweenWaves": return f.TimeBetweenIdx;
            }
            return -1;
        }
    }
}
