// Self-test of the grab points and borrowed hand poses (Revisions 2.9, 2.9.1), inside the stage "grab and bin checks".
// Grabs go through the calls the hand itself makes: InteractionHand.ForceGrab (the hand's Grab, grab point chosen by the
// game's GetBestGrabPoint) with the prop brought to the hand first (a direct grab happens where the hand is), and
// InteractionHand.DistanceGrab. The measuring stick is proven first on the game's own item (LootItem_JuiceGlass, spawned
// as the Vendo spawns), then every prop is measured the same way. On a desktop run without a headset the game's hands
// may be inactive (HandAnimator.Start not run: the palm frame is (0,0,0,0); InteractionHand.Update not run: no ease-in);
// the test then switches them on for these checks, as a headset session has them, and restores them afterwards (2.9.1).
// The settings file is edited on a copy in the self-test's output folder (the player's own file is never touched).
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace Friendly45Range
{
    /// <summary>self-test only: keeps an untracked controller where the test put it (written early in the physics step,
    /// the frame, and before rendering, after the device's empty pose would have been applied)</summary>
    [DefaultExecutionOrder(-32000)]
    public class F45HandHold : MonoBehaviour
    {
        public Vector3 Target;
        public Quaternion Rotation = Quaternion.identity;
        void Apply() { if (this != null && isActiveAndEnabled) transform.SetPositionAndRotation(Target, Rotation); }
        void OnEnable() { Application.onBeforeRender += Apply; Apply(); }
        void OnDisable() { Application.onBeforeRender -= Apply; }
        void FixedUpdate() => Apply();
        void Update() => Apply();
        void LateUpdate() => Apply();
    }

    public partial class Autotest
    {
        LevelBuilder gripLevel;
        /// <summary>what is being held: a prop of this level or the game's own item</summary>
        sealed class GripTarget
        {
            public string Name;
            public Footlong.Interactable Inter;
            public Footlong.Throwable Thr;
            public Rigidbody RB;
            public List<Footlong.GrabPoint> Points;
            public Footlong.HandPoseAsset Pose;
            public Func<bool> Broken;
            public Func<string> LastCollision;
        }

        static GripTarget TargetOf(F45Grabbable g)
        {
            var sh = g.GetComponents<F45Shatter>().FirstOrDefault(s => s.Info != null && s.Info.hasObject);
            return new GripTarget
            {
                Name = g.name, Inter = g.Interactable, Thr = g.Throwable, RB = g.RB, Points = g.GripPoints.ToList(),
                Pose = g.GripSetting?.Source?.mainPose, Broken = () => g == null || g.Broken,
                LastCollision = () => (object)sh != null ? sh.LastCollision : null,
            };
        }

        /// <summary>every grab is measured after the same settle time (game time), the game's item and the props alike</summary>
        const float GripSettle = 2.0f;
        // the criterion against the game's own items (the measuring sticks): their error plus this margin, never above the cap
        const float GripMarginM = 0.005f, GripMarginDeg = 5f, GripCapM = 0.025f, GripCapDeg = 20f;

        sealed class GripMeasure
        {
            public bool Held, OurPoint, PoseShown, Broken;
            public float Dist = float.MaxValue, Angle = float.MaxValue, Seconds, PalmNorm, HoldNorm, EaseIn, SinceHold = float.MaxValue;
            public string Point = "none", Pose = "none", Error, Placed = "";
            public string Collision = "";
            static bool Unit(float n) => Mathf.Abs(n - 1f) < 0.01f;
            /// <summary>held by its own grab point with its pose, and the frames are real (no tolerance on the numbers)</summary>
            public bool Valid => Error == null && Held && OurPoint && PoseShown && Unit(PalmNorm) && Unit(HoldNorm);
            public bool Within(float dist, float angle) => Valid && Dist <= dist && Angle <= angle;
            public override string ToString() => Error ?? $"held {Held}{(Broken ? " (it broke)" : "")}, grab point {Point} (the item's own: {OurPoint}), pose on the hand {Pose} (shown: {PoseShown}), " +
                $"palm {Dist * 1000f:0.0} mm and {Angle:0.0} degrees from the grab point's hold pose after {Seconds:0.00} s; quaternion lengths: the hand's palm frame {PalmNorm:0.###}, the hold pose {HoldNorm:0.###}" +
                (Unit(PalmNorm) ? "" : " (the hand has no palm frame: HandAnimator.Start has not run)") + $"; ease-in {EaseIn:0.###}, the hand's hold update ran {SinceHold < 0.5f}{Placed}{Collision}";
        }

        static float Norm(Quaternion q) => Mathf.Sqrt(q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w);

        /// <summary>the game's Wrist pose matching, measured: the item is held right when grabPoint * GetPalmHoldPose(hand)
        /// equals the hand's unanimated palm (InteractionHand.TargetItemPosition/Rotation make exactly that their target)</summary>
        static void Measure(Footlong.InteractionHand hand, GripTarget t, GripMeasure m)
        {
            m.Held = hand.IsHoldingSomething && hand.HoldingInteractable == t.Inter;
            m.Broken = t.Broken != null && t.Broken();
            var gp = hand.grabInfo.grabPoint;
            m.Point = gp != null ? gp.name : "none";
            m.OurPoint = gp != null && t.Points.Contains(gp);
            var shown = hand.animator != null ? hand.animator.GrabbingPoint : null;
            m.Pose = shown != null && shown.mainPose != null ? shown.mainPose.name : "none";
            m.PoseShown = gp != null && shown == gp && t.Pose != null && gp.mainPose == t.Pose;
            m.EaseIn = hand.grabInfo.easeIn;
            m.SinceHold = hand.TimeSinceHolding;
            if (gp == null || hand.animator == null) return;
            var hp = gp.GetPalmHoldPose(hand.xrHand);
            var palmRot = hand.animator.GetUnanimatedPalmRotation();
            m.PalmNorm = Norm(palmRot); m.HoldNorm = Norm(hp.rotation);
            var ep = gp.transform.TransformPoint(hp.position);
            var er = gp.transform.rotation * hp.rotation;
            m.Dist = Vector3.Distance(ep, hand.animator.GetUnanimatedPalmPosition());
            m.Angle = Quaternion.Angle(er, palmRot);
        }

        /// <summary>grab as the hand does, then wait until the palm settles on the hold pose (3 frames in tolerance) or 2 s of
        /// game time pass. Direct: the prop is first brought to the hand (8 cm in front of the palm, as it lies), because a
        /// direct grab only happens where the hand touches the item; the game's ease-in then brings its grab point into the
        /// hand. Distance: DistanceGrab from where it is. doNotDrop (the game's own hold timer) keeps the hand from letting go
        /// for want of a pressed grip button on a desktop without controllers.</summary>
        IEnumerator GrabAndMeasure(Footlong.InteractionHand hand, GripTarget t, bool distance, GripMeasure m)
        {
            try { if (hand.IsHoldingSomething) hand.ForceDrop(); } catch (Exception) { }
            try
            {
                hand.doNotDrop.Set(6f);
                if (distance) hand.DistanceGrab(t.Thr, Footlong.InteractionHand.GrabInput.Grip, false);
                else
                {
                    // the hand reaches the item: the item, as it lies, is put in front of the palm with its near side 3 cm
                    // away (clear of the hand, the other hand, and the ground: a direct grab starts from a touch, not from
                    // inside the item), then the hand's own grab
                    var palm = hand.animator.GetUnanimatedPalmPosition();
                    var fwd = hand.transform.forward; fwd.y = 0f; fwd = fwd.sqrMagnitude > 1e-4f ? fwd.normalized : Vector3.forward;
                    var cols = t.RB.GetComponentsInChildren<Collider>(false).Where(c => !c.isTrigger && c.attachedRigidbody == t.RB).ToList();
                    var bb = cols.Count > 0 ? cols[0].bounds : new Bounds(t.RB.worldCenterOfMass, Vector3.one * 0.1f);
                    foreach (var c in cols) bb.Encapsulate(c.bounds);
                    float reach = Mathf.Abs(fwd.x) * bb.extents.x + Mathf.Abs(fwd.z) * bb.extents.z;
                    var centerAt = palm + fwd * (reach + 0.03f);
                    float ground = OnGround(gripLevel, centerAt.x, centerAt.z).y;
                    if (centerAt.y - bb.extents.y < ground + 0.02f) centerAt.y = ground + 0.02f + bb.extents.y;
                    var shift = centerAt - bb.center;
                    bool kin = t.RB.isKinematic;
                    t.RB.isKinematic = true;
                    t.RB.position += shift; t.Inter.transform.position = t.RB.position;
                    t.RB.isKinematic = kin;
                    if (!kin) { t.RB.linearVelocity = Vector3.zero; t.RB.angularVelocity = Vector3.zero; }
                    Physics.SyncTransforms();
                    // what the item overlaps where it was put (anything but itself would be a test-made impact)
                    var overl = Physics.OverlapBox(centerAt, bb.extents * 0.98f, Quaternion.identity, ~0, QueryTriggerInteraction.Ignore)
                        .Where(c => c.attachedRigidbody != t.RB).Select(c => c.name).Distinct().Take(5).ToList();
                    m.Placed = $"; brought to the hand first (its near side 30 mm in front of the palm, as it lay; center {Vector3.Distance(centerAt, palm) * 1000f:0} mm from the palm, bottom {(centerAt.y - bb.extents.y - ground) * 1000f:0} mm above the ground; its box overlapped: {(overl.Count == 0 ? "nothing" : string.Join(", ", overl))})";
                    hand.ForceGrab(t.Inter, null, Footlong.InteractionHand.GrabInput.Grip);
                }
            }
            catch (Exception e) { m.Error = e.GetType().Name + ": " + e.Message; yield break; }
            // the same settle time for every grab (no early exit), then the measurement
            float g0 = Time.time, r0 = Time.realtimeSinceStartup;
            while (Time.time - g0 < GripSettle && Time.realtimeSinceStartup - r0 < 15f)
            {
                yield return new WaitForFixedUpdate();
                yield return null;
            }
            Measure(hand, t, m);
            var lc = t.LastCollision?.Invoke();
            if (lc != null) m.Collision = "; its last damaging collision: " + lc;
            m.Seconds = Time.time - g0;
        }

        static void PutBack(Rigidbody rb, Transform tr, Vector3 pos, Quaternion rot, bool kin)
        {
            if (rb == null) return;
            rb.isKinematic = true;
            rb.position = pos; rb.rotation = rot; tr.SetPositionAndRotation(pos, rot);
            rb.isKinematic = kin;
            if (!kin) { rb.linearVelocity = Vector3.zero; rb.angularVelocity = Vector3.zero; }
        }

        static void PutBack(F45Grabbable g, Vector3 pos, Quaternion rot, bool kin) { if (g != null) PutBack(g.RB, g.transform, pos, rot, kin); }

        // ------------------------------------------------------------------------------------------------ the hands
        /// <summary>what the test switched on or moved, to put back</summary>
        sealed class HandRig
        {
            public readonly List<GameObject> Activated = new List<GameObject>();
            public readonly List<Behaviour> Enabled = new List<Behaviour>();
            public readonly List<(Transform t, Vector3 p, Quaternion q)> Moved = new List<(Transform, Vector3, Quaternion)>();
            public readonly List<Renderer> Shown = new List<Renderer>();
            public readonly List<Behaviour> Disabled = new List<Behaviour>();
            public readonly List<F45HandHold> Holds = new List<F45HandHold>();
            public string Note = "";
        }

        static List<Renderer> HandRenderers(Footlong.InteractionHand hand)
        {
            var rs = new List<Renderer>();
            if (hand == null) return rs;
            if (hand.animator != null) rs.AddRange(hand.animator.GetComponentsInChildren<Renderer>(true));
            rs.AddRange(hand.GetComponentsInChildren<Renderer>(true));
            return rs.Where(r => r != null).Distinct().ToList();
        }

        static string HandState(Footlong.InteractionHand h)
        {
            var a = h.animator;
            var rs = HandRenderers(h);
            return $"{h.xrHand} hand: object active {h.gameObject.activeInHierarchy}, InteractionHand enabled {h.enabled}, HandAnimator {(a == null ? "none" : $"active {a.gameObject.activeInHierarchy}, enabled {a.enabled}")}, " +
                   $"palm frame length {(a != null ? Norm(a.GetUnanimatedPalmRotation()) : 0f):0.###}, palm at {(a != null ? a.GetUnanimatedPalmPosition() : Vector3.zero)}, hold update ran {h.TimeSinceHolding < 0.5f}; " +
                   $"renderers: {string.Join(", ", rs.Select(r => $"{r.name} ({r.GetType().Name}, enabled {r.enabled}, active {r.gameObject.activeInHierarchy}, layer {r.gameObject.layer} {LayerMask.LayerToName(r.gameObject.layer)})"))}";
        }

        /// <summary>switch the hands on as a headset session has them (inactive objects, disabled InteractionHand and
        /// HandAnimator), wait for HandAnimator.Start, and raise a hand lying at floor level to 1 m (the large pot hangs 30 cm
        /// under its rim grip)</summary>
        IEnumerator PrepareHands(LevelBuilder b, Footlong.InteractionHand[] hands, HandRig rig)
        {
            var sb = new System.Text.StringBuilder();
            foreach (var h in hands) sb.Append("before: " + HandState(h) + " | ");
            foreach (var h in hands)
            {
                foreach (var start in new[] { h.transform, h.animator != null ? h.animator.transform : null })
                    for (var t = start; t != null; t = t.parent)
                        if (!t.gameObject.activeSelf) { t.gameObject.SetActive(true); rig.Activated.Add(t.gameObject); }
                if (!h.enabled) { h.enabled = true; rig.Enabled.Add(h); }
                if (h.animator != null && !h.animator.enabled) { h.animator.enabled = true; rig.Enabled.Add(h.animator); }
            }
            for (int i = 0; i < 3; i++) yield return null;
            // untracked controllers are written back to the device's (empty) pose every frame (2.9.1's raise did not hold):
            // the pose drivers on the hand's chain are switched off for the checks, and an F45HandHold keeps the hand where
            // the test puts it: in front of the head, 30 cm to its side, 1 m above the ground (2.9.2)
            var head = Footlong.Singleton<Footlong.Player>.I != null ? Footlong.Singleton<Footlong.Player>.I.Head : null;
            foreach (var h in hands)
            {
                if (h.animator == null) continue;
                var chain = new List<string>();
                Transform driven = null;
                for (var t = h.transform; t != null; t = t.parent)
                {
                    foreach (var bh in t.GetComponents<Behaviour>())
                    {
                        if (bh == null) continue;
                        string tn = bh.GetType().Name;
                        chain.Add(t.name + ":" + tn + (bh.enabled ? "" : "(off)"));
                        if (bh.enabled && (tn.Contains("PoseDriver") || tn.Contains("TrackedPose") || tn.EndsWith("XRController") || tn.Contains("ControllerPose")))
                        { bh.enabled = false; rig.Disabled.Add(bh); if (driven == null) driven = t; }
                    }
                    if (t.GetComponent<Footlong.Player>() != null) break;
                }
                var c = driven ?? (h.controller != null ? h.controller : h.transform);
                var palm = h.animator.GetUnanimatedPalmPosition();
                var hp = head != null ? head.position : palm;
                var hf = head != null ? head.forward : Vector3.forward; hf.y = 0f; hf = hf.sqrMagnitude > 1e-4f ? hf.normalized : Vector3.forward;
                var hr = Vector3.Cross(Vector3.up, hf);
                var want = hp + hf * 0.35f + hr * (h.xrHand == Footlong.Input.XRHand.Left ? -0.30f : 0.30f);
                want.y = OnGround(b, want.x, want.z).y + 1.0f;
                rig.Moved.Add((c, c.position, c.rotation));
                var hold = c.gameObject.AddComponent<F45HandHold>();
                hold.Target = c.position + (want - palm);
                hold.Rotation = c.rotation;
                rig.Holds.Add(hold);
                sb.Append($"{h.xrHand} hand chain: {string.Join(", ", chain)}; held at {hold.Target} through {c.name} | ");
            }
            for (int i = 0; i < 4; i++) yield return null;
            foreach (var h in hands) sb.Append("after: " + HandState(h) + " | ");
            // which cameras draw the hands' layers (the game may draw hands with a camera of its own)
            int handMask = 0;
            foreach (var h in hands) foreach (var r in HandRenderers(h)) handMask |= 1 << r.gameObject.layer;
            var cams = FindObjectsByType<Camera>(FindObjectsInactive.Include, FindObjectsSortMode.None).Where(c => (c.cullingMask & handMask) != 0)
                .Select(c => $"{c.name} (enabled {c.enabled}, depth {c.depth}, mask 0x{c.cullingMask:X8})").ToList();
            sb.Append($"switched on: {rig.Activated.Count} object(s) ({string.Join(", ", rig.Activated.Select(g => g.name))}), {rig.Enabled.Count} component(s); hands raised: {rig.Moved.Count}; cameras drawing the hands' layers (mask 0x{handMask:X8}): {(cams.Count == 0 ? "none" : string.Join(", ", cams))}");
            rig.Note = sb.ToString();
        }

        static void RestoreHands(Footlong.InteractionHand[] hands, HandRig rig)
        {
            foreach (var h in hands) try { if (h.IsHoldingSomething) h.ForceDrop(); } catch (Exception) { }
            foreach (var r in rig.Shown) if (r != null) r.enabled = false;
            foreach (var hold in rig.Holds) if (hold != null) Destroy(hold);
            foreach (var (t, p, q) in rig.Moved) if (t != null) t.SetPositionAndRotation(p, q);
            foreach (var c in rig.Disabled) if (c != null) c.enabled = true;
            foreach (var c in rig.Enabled) if (c != null) c.enabled = false;
            for (int i = rig.Activated.Count - 1; i >= 0; i--) if (rig.Activated[i] != null) rig.Activated[i].SetActive(false);
            rig.Shown.Clear(); rig.Moved.Clear(); rig.Enabled.Clear(); rig.Activated.Clear(); rig.Disabled.Clear(); rig.Holds.Clear();
        }

        /// <summary>two pictures of what the hand holds, with the hands' renderers on and their layers in the camera's mask</summary>
        IEnumerator GripPictures(LevelBuilder b, Footlong.InteractionHand hand, string id, HandRig rig)
        {
            int mask = 0;
            foreach (var r in HandRenderers(hand))
            {
                mask |= 1 << r.gameObject.layer;
                if (!r.enabled) { r.enabled = true; rig.Shown.Add(r); }
            }
            var palm = hand.animator.GetUnanimatedPalmPosition();
            yield return StartCoroutine(Picture(b, $"grip_{id}_a", palm + new Vector3(0.30f, 0.12f, -0.30f), palm, 40f, mask));
            yield return StartCoroutine(Picture(b, $"grip_{id}_b", palm + new Vector3(-0.32f, 0.20f, 0.22f), palm, 40f, mask));
            foreach (var r in rig.Shown) if (r != null) r.enabled = false;
            rig.Shown.Clear();
        }

        IEnumerator WaitReload(F45Grips gr, int reloads0, Func<bool> applied, float limit = 6f)
        {
            float r0 = Time.realtimeSinceStartup;
            while (Time.realtimeSinceStartup - r0 < limit && !(gr.Reloads > reloads0 && applied())) yield return null;
        }

        static void EditTestFile(string path, Action<JObject> edit)
        {
            var j = JObject.Parse(File.ReadAllText(path));
            edit(j);
            File.WriteAllText(path, j.ToString());
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(2));       // clearly newer, whatever the file system's resolution
        }

        // ------------------------------------------------------------------------------------------------ the checks
        IEnumerator GripChecks(LevelBuilder b)
        {
            var p = Footlong.Singleton<Footlong.Player>.I;
            var right = p != null ? p.RightInteractionHand : null;
            var left = p != null ? p.LeftInteractionHand : null;
            var gr = F45Grips.Current;
            gripLevel = b;
            if (gr == null || right == null || left == null)
            {
                Check("grab points and borrowed hand poses set up for the pickup props", false, $"grips {gr != null}, hands {right != null}/{left != null}");
                yield return StartCoroutine(OldDistanceGrab(b, left ?? right, "grab points not set up"));
                yield break;
            }
            float w0 = Time.realtimeSinceStartup;
            while (!gr.Ready && Time.realtimeSinceStartup - w0 < 20f) yield return null;
            var present = F45Grips.Recipes.Select(r => r.Id).Where(id => b.Grabbables.Any(g => g != null && g.PropId == id)).ToList();
            var ready = present.Where(id => gr.Settings.TryGetValue(id, out var st) && st.Enabled && st.Source != null).ToList();
            Check("grab points and borrowed hand poses set up for the pickup props", gr.Ready && ready.Count == present.Count && present.Count > 0,
                  $"ready {gr.Ready}; {ready.Count} of {present.Count} prop kinds with a borrowed pose: " + string.Join("; ", present.Select(id => $"{id}: {(gr.Settings.TryGetValue(id, out var st) ? st.Summary : "none")}; shape {(gr.Shapes.TryGetValue(id, out var sh) ? sh.ToString() : "?")}")) +
                  $"; standee and clay thrower: free hold (no single sensible grip); settings file {gr.FilePath} (written {gr.FileWrites} time(s) in this load)");
            foreach (var e in gr.Events.ToList()) Log("grips log: " + e);

            var hands = new[] { right, left };
            var rig = new HandRig();
            yield return StartCoroutine(PrepareHands(b, hands, rig));
            Log("grips: the hands for these checks: " + rig.Note);
            try
            {
                // ---- the measuring sticks: the game's own items, spawned as the Vendo spawns, put through the identical direct
                // and distance grab with the same settle time. The juice glass carries the can's pose, the small plate the
                // plate-edge pose (pigeons, plate, pots). They define what "held in its pose" reads in this session (the
                // game's velocity-driven hold settles a few mm and degrees off the ideal); they only fail when not held
                // at all or absurd (over 25 mm or 20 degrees).
                var sticks = new Dictionary<string, (GripMeasure direct, GripMeasure dist)>();
                foreach (var item in new[] { "LootItem_JuiceGlass", "LootItem_Plate_Small" })
                {
                    var def = Footlong.Content.ContentLoadManager.GetAssetsOfType<Footlong.Content.ItemDef>().FirstOrDefault(d => d != null && d.name == item);
                    GameObject obj = null;
                    if (def != null)
                    {
                        bool done = false;
                        var spot = OnGround(b, b.SpawnPos.x + 2.5f, b.SpawnPos.z + 1.5f) + Vector3.up * 0.1f;
                        SpawnInto(def, spot, g => { obj = g; done = true; });
                        float t0 = Time.realtimeSinceStartup;
                        while (!done && Time.realtimeSinceStartup - t0 < 10f) yield return null;
                        yield return StartCoroutine(WaitGame(0.3f, 5f));
                    }
                    var thr = obj != null ? obj.GetComponentInChildren<Footlong.Throwable>() : null;
                    string what = $"the measuring stick: the game's own {item} is held in its pose by the same formula";
                    if (thr == null) { Check(what, false, $"could not be spawned (item {(def != null ? "found" : "not found")}, spawned {obj != null})"); if (obj != null) Destroy(obj); continue; }
                    var inter = thr.GetComponent<Footlong.Interactable>();
                    var gt = new GripTarget { Name = item, Inter = inter, Thr = thr, RB = thr.GetComponent<Rigidbody>(), Points = inter.GrabPoints.ToList(), Pose = inter.GrabPoints.FirstOrDefault()?.mainPose, Broken = () => false };
                    var home = gt.RB.position; var homeRot = gt.RB.rotation;
                    var direct = new GripMeasure();
                    yield return StartCoroutine(GrabAndMeasure(right, gt, false, direct));
                    try { right.ForceDrop(); } catch (Exception) { }
                    PutBack(gt.RB, gt.Inter.transform, home, homeRot, false);
                    yield return StartCoroutine(WaitGame(0.3f, 5f));
                    var dist = new GripMeasure();
                    yield return StartCoroutine(GrabAndMeasure(left, gt, true, dist));
                    try { left.ForceDrop(); } catch (Exception) { }
                    Check(what, direct.Within(GripCapM, GripCapDeg) && dist.Within(GripCapM, GripCapDeg),
                          $"{obj.name}, grab points {string.Join(", ", gt.Points.Select(g => g.name))}, pose {gt.Pose?.name}; after {GripSettle:0.0} s: direct grab, right hand: {direct}; distance grab, left hand: {dist} (the reference for the props; fails only when not held or over {GripCapM * 1000f:0} mm / {GripCapDeg:0} degrees)");
                    if (direct.Valid && dist.Valid) sticks[gt.Pose != null ? gt.Pose.name : item] = (direct, dist);
                    Destroy(obj);
                    yield return null;
                }

                // ---- every prop kind with a grab point: a direct grab (right hand) and a distance grab (left hand), against the
                // game's item with the same pose: its error plus 5 mm and 5 degrees, never above 25 mm and 20 degrees
                foreach (var id in ready)
                {
                    var g = b.Grabbables.FirstOrDefault(x => x != null && x.PropId == id && !x.Broken && x.isActiveAndEnabled && x.GripPoints.Count > 0 && !x.Interactable.IsBeingHeld);
                    if (g == null) { Check($"{id} is held by its grab point (direct and distance grab)", false, "no intact one left"); continue; }
                    var home = g.RB.position; var homeRot = g.RB.rotation; bool kin = g.RB.isKinematic;
                    var st = gr.Settings[id];
                    string poseName = st.Source.mainPose.name;
                    bool haveStick = sticks.TryGetValue(poseName, out var stick);
                    float dLimD = haveStick ? Mathf.Min(stick.direct.Dist + GripMarginM, GripCapM) : GripCapM, aLimD = haveStick ? Mathf.Min(stick.direct.Angle + GripMarginDeg, GripCapDeg) : GripCapDeg;
                    float dLimR = haveStick ? Mathf.Min(stick.dist.Dist + GripMarginM, GripCapM) : GripCapM, aLimR = haveStick ? Mathf.Min(stick.dist.Angle + GripMarginDeg, GripCapDeg) : GripCapDeg;
                    var direct = new GripMeasure();
                    yield return StartCoroutine(GrabAndMeasure(right, TargetOf(g), false, direct));
                    if (direct.Held) yield return StartCoroutine(GripPictures(b, right, id, rig));
                    try { right.ForceDrop(); } catch (Exception) { }
                    PutBack(g, home, homeRot, kin);
                    yield return StartCoroutine(WaitGame(0.3f, 5f));
                    int pulled0 = DistanceGrabFix.Pulled;
                    var dist = new GripMeasure();
                    if (!g.Broken) yield return StartCoroutine(GrabAndMeasure(left, TargetOf(g), true, dist));
                    else dist.Error = "it broke in the direct grab";
                    bool stepAside = DistanceGrabFix.Pulled == pulled0;
                    try { left.ForceDrop(); } catch (Exception) { }
                    PutBack(g, home, homeRot, kin);
                    yield return StartCoroutine(WaitGame(0.3f, 5f));
                    Check($"{id} is held by its grab point (direct and distance grab)", haveStick && direct.Within(dLimD, aLimD) && dist.Within(dLimR, aLimR) && stepAside,
                          $"{g.name}, borrowed from {st.Item} ({st.Source.name}), pose asset {poseName}; after {GripSettle:0.0} s: " +
                          $"direct grab, right hand: {direct.Dist * 1000f:0.0} mm / {direct.Angle:0.0} deg (game's item {(haveStick ? $"{stick.direct.Dist * 1000f:0.0} mm / {stick.direct.Angle:0.0} deg" : "not measured")}; limit {dLimD * 1000f:0.0} mm / {aLimD:0.0} deg); " +
                          $"distance grab, left hand: {dist.Dist * 1000f:0.0} mm / {dist.Angle:0.0} deg (game's item {(haveStick ? $"{stick.dist.Dist * 1000f:0.0} mm / {stick.dist.Angle:0.0} deg" : "not measured")}; limit {dLimR * 1000f:0.0} mm / {aLimR:0.0} deg); " +
                          $"the mod's distance-grab pull stepped aside: {stepAside}. Direct: {direct}. Distance: {dist}");
                }

                // ---- the settings file: a copy in the self-test's folder is edited (the player's own is never changed)
                string real = gr.FilePath, test = Path.Combine(_out, "F45_grips_test.json");
                float canMove0 = float.NaN;
                bool copied = false;
                try { if (File.Exists(real)) { File.Copy(real, test, true); copied = true; } } catch (Exception e) { Log("grips: copying the settings file failed: " + e.Message); }
                if (!copied)
                {
                    Check("editing the grips file changes the next grab", false, $"no settings file at {real} to copy");
                    yield return StartCoroutine(OldDistanceGrab(b, left, "no settings file"));
                }
                else
                {
                    int rl = gr.Reloads;
                    gr.UseFile(test);
                    yield return StartCoroutine(WaitReload(gr, rl, () => true));
                    // 1. the can 2 cm higher in the hand: move y + 0.02
                    var can = b.Grabbables.FirstOrDefault(x => x != null && x.PropId == "SodaCanSarge" && !x.Broken && x.isActiveAndEnabled && x.GripPoints.Count > 0);
                    if (can != null)
                    {
                        float S = can.transform.lossyScale.x;
                        var before = can.GripPoints[0].transform.localPosition * S;
                        float my0 = can.GripSetting.Move.y;
                        canMove0 = my0;
                        rl = gr.Reloads;
                        EditTestFile(test, j => { var mv = (JArray)j["props"]["SodaCanSarge"]["move"]; mv[1] = (float)mv[1] + 0.02f; });
                        yield return StartCoroutine(WaitReload(gr, rl, () => can.GripSetting != null && Mathf.Abs(can.GripSetting.Move.y - (my0 + 0.02f)) < 1e-4f));
                        var after = can.GripPoints.Count > 0 ? can.GripPoints[0].transform.localPosition * S : before;
                        var home = can.RB.position; var homeRot = can.RB.rotation;
                        var m = new GripMeasure();
                        yield return StartCoroutine(GrabAndMeasure(right, TargetOf(can), false, m));
                        float rise = right.animator != null ? Vector3.Dot(can.transform.position - right.animator.GetUnanimatedPalmPosition(), can.transform.up) : float.NaN;
                        try { right.ForceDrop(); } catch (Exception) { }
                        PutBack(can, home, homeRot, false);
                        float moved = (before - after).y;
                        bool cst = sticks.TryGetValue(can.GripSetting?.Source?.mainPose?.name ?? "", out var cs);
                        float cdl = cst ? Mathf.Min(cs.direct.Dist + GripMarginM, GripCapM) : GripCapM, cal = cst ? Mathf.Min(cs.direct.Angle + GripMarginDeg, GripCapDeg) : GripCapDeg;
                        Check("editing the grips file changes the next grab", Mathf.Abs(moved - 0.02f) < 0.001f && cst && m.Within(cdl, cal),
                              $"move y {my0:0.###} -> {my0 + 0.02f:0.###} on the test copy; reloads {gr.Reloads - rl}; the can's grab point went {moved * 1000f:0.0} mm down its axis (so the can sits 20 mm higher in the hand; can center {rise * 1000f:0} mm from the palm along its axis now); next grab ({cdl * 1000f:0.0} mm / {cal:0.0} deg allowed, from the game's glass): {m}; grips log: {gr.Events.LastOrDefault()}");
                    }
                    else Check("editing the grips file changes the next grab", false, "no intact soda can with a grab point");

                    // 2. the 10-inch plate switched off: the free hold and 2.6's distance-grab pull come back
                    var plate = b.Grabbables.FirstOrDefault(x => x != null && x.PropId == "SteelPlate10InchRound" && !x.Broken && x.isActiveAndEnabled);
                    if (plate != null)
                    {
                        rl = gr.Reloads;
                        EditTestFile(test, j => { j["props"]["SteelPlate10InchRound"]["enabled"] = false; });
                        yield return StartCoroutine(WaitReload(gr, rl, () => plate.GripPoints.Count == 0));
                        var home = plate.RB.position; var homeRot = plate.RB.rotation;
                        try { right.doNotDrop.Set(3f); right.ForceGrab(plate.Interactable, null, Footlong.InteractionHand.GrabInput.Grip); } catch (Exception) { }
                        yield return StartCoroutine(WaitGame(0.3f, 5f));
                        bool free = right.IsHoldingSomething && right.HoldingInteractable == plate.Interactable && right.grabInfo.grabPoint == null;
                        try { right.ForceDrop(); } catch (Exception) { }
                        PutBack(plate, home, homeRot, false);
                        Check("an entry switched off gives the free hold back", plate.GripPoints.Count == 0 && free,
                              $"enabled false on the test copy: the plate has {plate.GripPoints.Count} grab points ({plate.GripNote}); a direct grab holds it with no grab point: {free}");
                        yield return StartCoroutine(OldDistanceGrab(b, left, "the 10-inch plate's grip entry switched off"));
                    }
                    else
                    {
                        Check("an entry switched off gives the free hold back", false, "no intact 10-inch plate");
                        yield return StartCoroutine(OldDistanceGrab(b, left, "no plate"));
                    }
                    // back to the player's file
                    rl = gr.Reloads;
                    gr.UseFile(null);
                    yield return StartCoroutine(WaitReload(gr, rl, () => plate == null || plate.GripPoints.Count > 0));
                    Check("back on the player's grips file, as it was", gr.FilePath == real && (plate == null || plate.GripPoints.Count > 0) && (can == null || float.IsNaN(canMove0) || Mathf.Abs((can.GripSetting?.Move.y ?? 99f) - canMove0) < 1e-4f),
                          $"file {gr.FilePath}; plate grab points {plate?.GripPoints.Count}; can move y {can?.GripSetting?.Move.y}");
                    try { File.Delete(test); } catch (Exception) { }
                }

                // ---- breaking a held prop releases the hand
                var pot = b.Grabbables.FirstOrDefault(x => x != null && (x.PropId == "ClayPotSmall" || x.PropId == "ClayPotLarge") && !x.Broken && x.isActiveAndEnabled && x.GripPoints.Count > 0);
                if (pot != null)
                {
                    var m = new GripMeasure();
                    yield return StartCoroutine(GrabAndMeasure(right, TargetOf(pot), false, m));
                    bool heldBefore = right.IsHoldingSomething && right.HoldingInteractable == pot.Interactable;
                    var col = pot.GetComponentsInChildren<Collider>(false).FirstOrDefault(c => c.GetComponent<F45HitRelay>() != null);
                    if (col != null) Shoot(col, col.bounds.center + Vector3.up * 2f + Vector3.forward * 1f, 0.0149f, 253f);
                    yield return StartCoroutine(WaitGame(0.3f, 5f));
                    bool released = !(right.IsHoldingSomething && right.HoldingInteractable == pot.Interactable);
                    Check("breaking a held prop (with a grab point) releases the hand", heldBefore && pot.Broken && released,
                          $"{pot.name} held by {m.Point}: {heldBefore}; a .45 ball through the hit relay: broken {pot.Broken}; hand released {released} (holding {(right.IsHoldingSomething ? right.HoldingInteractable?.name : "nothing")})");
                    try { if (right.IsHoldingSomething) right.ForceDrop(); } catch (Exception) { }
                }
                else Check("breaking a held prop (with a grab point) releases the hand", false, "no intact pot with a grab point");

                // ---- the standee's kinematic rule (no grab point: free hold): dynamic while held, kinematic where let go
                var stand = b.Grabbables.FirstOrDefault(x => x != null && x.KinematicLocked && !x.Broken && x.isActiveAndEnabled);
                if (stand != null)
                {
                    var home = stand.RB.position; var homeRot = stand.RB.rotation;
                    bool kin0 = stand.RB.isKinematic;
                    try { right.doNotDrop.Set(3f); right.ForceGrab(stand.Interactable, null, Footlong.InteractionHand.GrabInput.Grip); } catch (Exception) { }
                    yield return StartCoroutine(WaitGame(0.2f, 5f));
                    bool dyn = !stand.RB.isKinematic && right.HoldingInteractable == stand.Interactable;
                    try { right.ForceDrop(); } catch (Exception) { }
                    yield return StartCoroutine(WaitGame(0.1f, 5f));
                    bool kin1 = stand.RB.isKinematic;
                    PutBack(stand, home, homeRot, true);
                    Check("standees: dynamic while held, kinematic again where let go (with grab points in the level)", kin0 && dyn && kin1 && stand.GripPoints.Count == 0,
                          $"{stand.name}: kinematic before {kin0}, while held dynamic {dyn}, after letting go kinematic {kin1}; grab points {stand.GripPoints.Count} ({stand.GripNote})");
                }
                else Check("standees: dynamic while held, kinematic again where let go (with grab points in the level)", false, "no standee");
            }
            finally
            {
                RestoreHands(hands, rig);
            }
            Log("grips: hands restored: " + string.Join(" | ", hands.Select(HandState)));
            foreach (var e in gr.Events.Skip(Math.Max(0, gr.Events.Count - 12)).ToList()) Log("grips log: " + e);
        }

        /// <summary>2.6's check, unchanged in what it tests: a remote grab of a prop without a grab point brings it into the
        /// hand through the mod's pull (DistanceGrabFix)</summary>
        IEnumerator OldDistanceGrab(LevelBuilder b, Footlong.InteractionHand hand, string why)
        {
            var dplate = b.Grabbables.FirstOrDefault(g => g != null && g.isActiveAndEnabled && !g.Broken && g.name.Contains("SteelPlate10InchRound") && g.GripPoints.Count == 0)
                         ?? b.Grabbables.FirstOrDefault(g => g != null && g.isActiveAndEnabled && !g.Broken && !g.KinematicLocked && g.GripPoints.Count == 0);
            if (hand != null && dplate != null)
            {
                if (hand.IsHoldingSomething) hand.ForceDrop();
                var start = dplate.RB.position; var startRot = dplate.RB.rotation;
                float handDist = Vector3.Distance(start, hand.transform.position);
                int pulled0 = DistanceGrabFix.Pulled;
                string err = null;
                try { hand.doNotDrop.Set(3f); hand.DistanceGrab(dplate.Throwable, Footlong.InteractionHand.GrabInput.Grip, false); }
                catch (Exception e) { err = e.GetType().Name + ": " + e.Message; }
                yield return new WaitForSecondsRealtime(1.5f);
                bool held = hand.IsHoldingSomething && hand.HoldingInteractable == dplate.Interactable;
                Vector3 palm = hand.animator != null ? hand.animator.GetUnanimatedPalmPosition() : hand.transform.position;
                float gap = float.MaxValue;
                foreach (var c in dplate.RB.GetComponentsInChildren<Collider>(false))
                    if (!c.isTrigger && c.attachedRigidbody == dplate.RB) gap = Mathf.Min(gap, Vector3.Distance(c.ClosestPoint(palm), palm));
                Check("a distance grab brings the prop into the hand", err == null && held && DistanceGrabFix.Pulled > pulled0 && gap < 0.05f,
                      $"{dplate.name} ({why}), {handDist:F1} m from the hand: {(err ?? "DistanceGrab called")}, held {held}, pulled {DistanceGrabFix.Pulled - pulled0} ({DistanceGrabFix.Last}), surface-to-palm {gap:F3} m after 1.5 s (pass under 0.05)");
                try { if (hand.IsHoldingSomething) hand.ForceDrop(); } catch (Exception) { }
                PutBack(dplate, start, startRot, false);
                yield return new WaitForSecondsRealtime(0.5f);
            }
            else Check("a distance grab brings the prop into the hand", false, $"hand {hand != null}, grabbable prop without a grab point {dplate != null} ({why})");
        }
    }
}
