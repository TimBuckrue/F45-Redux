// Self-test of the grab points and borrowed hand poses (Revisions 2.9, 2.9.1), inside the stage "grab and bin checks".
// Grabs go through the calls the hand itself makes: InteractionHand.ForceGrab (the hand's Grab, grab point chosen by the
// game's GetBestGrabPoint) with the prop brought to the hand first (a direct grab happens where the hand is), and
// InteractionHand.DistanceGrab. The measuring stick is proven first on the game's own item (LootItem_JuiceGlass, spawned
// as the Vendo spawns), then every prop is measured the same way. On a desktop run without a headset the game's hands
// may be inactive (HandAnimator.Start not run: the palm frame is (0,0,0,0); InteractionHand.Update not run: no ease-in);
// the test then switches them on for these checks, as a headset session has them, and restores them afterwards (2.9.1).
// 4.3: from 2.9.2 to 4.3 the desktop measurement never worked: the game's HandTrackingDriver put the controllers back at
// the device's empty pose in every Update, so the item was held where the test put the hand and the palm was read at the
// rest pose (1.48 m and 60 degrees off, the game's own items too). The driver is now off for the checks, each palm must
// be within 10 mm of where the test put it, and a measurement from a palm elsewhere does not count.
// The settings file is edited on a copy in the self-test's output folder (the player's own file is never touched).
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;

namespace F45Redux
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
            public Footlong.HandPoseAsset Pose2;      // 4.3: the pots' body grip pose (a hand at the side takes it)
            public Func<bool> Broken;
            public Func<string> LastCollision;
        }

        static GripTarget TargetOf(F45Grabbable g)
        {
            var sh = g.GetComponents<F45Shatter>().FirstOrDefault(s => s.Info != null && s.Info.hasObject);
            return new GripTarget
            {
                Name = g.name, Inter = g.Interactable, Thr = g.Throwable, RB = g.RB, Points = g.GripPoints.ToList(),
                Pose = g.GripSetting?.Source?.mainPose, Pose2 = g.GripSetting?.Body?.Asset, Broken = () => g == null || g.Broken,
                LastCollision = () => (object)sh != null ? sh.LastCollision : null,
            };
        }

        /// <summary>4.3: a pose asset against a built-in pose: the wrist (hold) and the thumb's and four fingers' proximal bones
        /// of both hands, rotations within 0.01 degrees (in double precision: Quaternion.Angle reads 0 below about 0.1
        /// degree), the wrist within 0.01 mm</summary>
        static bool SamePose(Footlong.HandPoseAsset a, HandPoseFiles.HandPoseData d, out string note)
        {
            note = "no pose";
            if (a == null || d == null || a.rightHandPose == null || a.leftHandPose == null || d.Right == null || d.Left == null) return false;
            double worstA = 0, worstP = 0;
            foreach (var (p, q) in new[] { (a.rightHandPose, d.Right), (a.leftHandPose, d.Left) })
            {
                foreach (int i in new[] { 1, 3, 7, 12, 17, 22 })
                {
                    Quaternion x = p.boneRotations[i], y = q.boneRotations[i];
                    double s = (double)x.x * y.x + (double)x.y * y.y + (double)x.z * y.z + (double)x.w * y.w < 0 ? -1 : 1;
                    double dx = x.x - s * y.x, dy = x.y - s * y.y, dz = x.z - s * y.z, dw = x.w - s * y.w;
                    worstA = Math.Max(worstA, 4 * Math.Asin(Math.Min(1, Math.Sqrt(dx * dx + dy * dy + dz * dz + dw * dw) / 2)) * 180 / Math.PI);
                }
                worstP = Math.Max(worstP, (p.bonePositions[1] - q.bonePositions[1]).magnitude);
            }
            note = $"worst of 12 bones {worstA:0.00000} deg, wrists {worstP * 1000:0.00000} mm";
            return worstA < 0.01 && worstP < 1e-5;
        }

        /// <summary>every grab is measured after the same settle time (game time), the game's item and the props alike</summary>
        const float GripSettle = 2.0f;
        // the criterion against the game's own items (the measuring sticks): their error plus this margin, never above the cap
        const float GripMarginM = 0.005f, GripMarginDeg = 5f, GripCapM = 0.025f, GripCapDeg = 20f;

        sealed class GripMeasure
        {
            public bool Held, OurPoint, PoseShown, Broken;
            public float Dist = float.MaxValue, Angle = float.MaxValue, Seconds, PalmNorm, HoldNorm, EaseIn, SinceHold = float.MaxValue;
            /// <summary>4.3: how far the holding hand's palm was from where the test put it when measured (-1: not known)</summary>
            public float PalmOff = -1f;
            public string Point = "none", Pose = "none", Error, Placed = "";
            public string Collision = "";
            static bool Unit(float n) => Mathf.Abs(n - 1f) < 0.01f;
            /// <summary>held by its own grab point with its pose, the frames are real, and the hand was where the test put it
            /// (no tolerance on the numbers)</summary>
            public bool Valid => Error == null && Held && OurPoint && PoseShown && Unit(PalmNorm) && Unit(HoldNorm) && PalmOff >= 0f && PalmOff <= HandPlacedM;
            public bool Within(float dist, float angle) => Valid && Dist <= dist && Angle <= angle;
            public override string ToString() => Error ?? $"held {Held}{(Broken ? " (it broke)" : "")}, grab point {Point} (the item's own: {OurPoint}), pose on the hand {Pose} (shown: {PoseShown}), " +
                $"palm {Dist * 1000f:0.0} mm and {Angle:0.0} degrees from the grab point's hold pose after {Seconds:0.00} s; quaternion lengths: the hand's palm frame {PalmNorm:0.###}, the hold pose {HoldNorm:0.###}" +
                (Unit(PalmNorm) ? "" : " (the hand has no palm frame: HandAnimator.Start has not run)") +
                (PalmOff < 0f ? "; the hand's place not known" : $"; the palm {PalmOff * 1000f:0.0} mm from where the test put the hand{(PalmOff <= HandPlacedM ? "" : " (MOVED: not a measurement)")}") +
                $"; ease-in {EaseIn:0.###}, the hand's hold update ran {SinceHold < 0.5f}{Placed}{Collision}";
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
            m.PoseShown = gp != null && shown == gp && ((t.Pose != null && gp.mainPose == t.Pose) || (t.Pose2 != null && gp.mainPose == t.Pose2) || PoseFiles.IsFilePose(gp.mainPose));   // 4.3: or a pose file's own pose
            m.EaseIn = hand.grabInfo.easeIn;
            m.SinceHold = hand.TimeSinceHolding;
            if (gp == null || hand.animator == null) return;
            var hp = gp.GetPalmHoldPose(hand.xrHand);
            var palmRot = hand.animator.GetUnanimatedPalmRotation();
            m.PalmNorm = Norm(palmRot); m.HoldNorm = Norm(hp.rotation);
            var ep = gp.transform.TransformPoint(hp.position);
            var er = gp.transform.rotation * hp.rotation;
            var palm = hand.animator.GetUnanimatedPalmPosition();
            m.Dist = Vector3.Distance(ep, palm);
            m.Angle = Quaternion.Angle(er, palmRot);
            // 4.3: read from the hand that holds the item, where the test put it: a palm elsewhere is no measurement
            m.PalmOff = placedPalms != null && placedPalms.TryGetValue(hand, out var at) ? Vector3.Distance(palm, at) : -1f;
        }

        /// <summary>4.3: where PrepareHands put each palm, while the grip checks run (null outside them)</summary>
        static Dictionary<Footlong.InteractionHand, Vector3> placedPalms;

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
            /// <summary>4.3: where each hand's palm was put, and why the hands are not there (null: they are)</summary>
            public readonly Dictionary<Footlong.InteractionHand, Vector3> PalmAt = new Dictionary<Footlong.InteractionHand, Vector3>();
            public readonly Dictionary<Footlong.InteractionHand, F45HandHold> HoldOf = new Dictionary<Footlong.InteractionHand, F45HandHold>();
            public string NotPlaced = "not prepared";
            public string Note = "";
        }

        /// <summary>4.3: how far a palm may be from where the test put it before a measurement does not count</summary>
        const float HandPlacedM = 0.01f;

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
                        // 4.3: the game's own driver, on the Playspace (execution order -100), writes both controllers'
                        // local poses from the device in every Update, after F45HandHold's Update (-32000). The hold then
                        // stood only in the physics step and LateUpdate: the item was held where the test put the hand,
                        // and the test, reading between Update and LateUpdate, read the palm at the untracked rest pose,
                        // 1.48 m and 60 degrees away. Off for the checks, so nothing moves the hands back. It moves the
                        // controllers, not the object it sits on, so it is not the object to hold
                        else if (bh.enabled && tn == "HandTrackingDriver")
                        { bh.enabled = false; rig.Disabled.Add(bh); }
                    }
                    if (t.GetComponent<Footlong.Player>() != null) break;
                }
                var c = driven ?? (h.controller != null ? h.controller : h.transform);
                var palm = h.animator.GetUnanimatedPalmPosition();
                var hp = head != null ? head.position : palm;
                var hf = head != null ? head.forward : Vector3.forward; hf.y = 0f; hf = hf.sqrMagnitude > 1e-4f ? hf.normalized : Vector3.forward;
                var hr = Vector3.Cross(Vector3.up, hf);
                // 4.3: 60 cm in front of the head (was 35): with the palm now really there, an item put 30 mm in front of it
                // must clear the player's own body colliders (the 4.2 log: "its box overlapped: Player, head, torso")
                var want = hp + hf * 0.60f + hr * (h.xrHand == Footlong.Input.XRHand.Left ? -0.30f : 0.30f);
                want.y = OnGround(b, want.x, want.z).y + 1.0f;
                rig.Moved.Add((c, c.position, c.rotation));
                var hold = c.gameObject.AddComponent<F45HandHold>();
                hold.Target = c.position + (want - palm);
                var cr = c.rotation;
                hold.Rotation = Mathf.Abs(Norm(cr) - 1f) < 0.01f ? cr : Quaternion.LookRotation(hf, Vector3.up);
                rig.Holds.Add(hold);
                rig.HoldOf[h] = hold;
                rig.PalmAt[h] = want;
                sb.Append($"{h.xrHand} hand chain: {string.Join(", ", chain)}; held at {hold.Target} through {c.name} | ");
            }
            for (int i = 0; i < 4; i++) yield return null;
            // 4.3: the hands must be where the test put them, read at the time the checks read them (between Update
            // and LateUpdate, after a physics step)
            yield return new WaitForFixedUpdate();
            yield return null;
            // 4.3: the hold's target was aimed from a palm read in the frame the game's driver was switched off, which is
            // not where the palm sits on the held controller (a 4.3 run: controller held at (0.33, 0.84, 0.32), palm then at
            // (0.30, 0.82, 0.32), 992 mm from the aim point). The palm is now brought to its place by what it reads: the
            // remaining error is added to the hold's target and read again, up to three times
            var steps = new Dictionary<Footlong.InteractionHand, List<float>>();
            for (int pass = 0; pass < 3; pass++)
            {
                bool moved = false;
                foreach (var h in hands)
                {
                    if (h.animator == null || !rig.PalmAt.TryGetValue(h, out var at) || !rig.HoldOf.TryGetValue(h, out var hold) || hold == null) continue;
                    var err = at - h.animator.GetUnanimatedPalmPosition();
                    if (!steps.TryGetValue(h, out var l)) steps[h] = l = new List<float>();
                    l.Add(err.magnitude);
                    if (err.magnitude <= 0.001f) continue;
                    hold.Target += err;
                    moved = true;
                }
                if (!moved) break;
                for (int i = 0; i < 2; i++) yield return null;
                yield return new WaitForFixedUpdate();
                yield return null;
            }
            var off = new List<string>();
            foreach (var h in hands)
            {
                if (h.animator == null || !rig.PalmAt.TryGetValue(h, out var at)) { off.Add($"{h.xrHand}: not placed"); continue; }
                float d = Vector3.Distance(h.animator.GetUnanimatedPalmPosition(), at);
                sb.Append($"{h.xrHand} palm placed: {(steps.TryGetValue(h, out var l) ? string.Join(" -> ", l.Select(x => $"{x * 1000f:0} mm")) + " -> " : "")}{d * 1000f:0.0} mm from its place, the controller held at {(rig.HoldOf.TryGetValue(h, out var hh) && hh != null ? hh.Target.ToString() : "?")} | ");
                if (d > HandPlacedM) off.Add($"{h.xrHand}: the palm is {d * 1000f:0} mm from where the test put it");
            }
            rig.NotPlaced = off.Count > 0 ? string.Join("; ", off) : null;
            foreach (var h in hands) sb.Append("after: " + HandState(h) + " | ");
            sb.Append($"hands placed: {(rig.NotPlaced == null ? $"both palms within {HandPlacedM * 1000f:0} mm of where the test put them" : rig.NotPlaced)} | ");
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
            rig.Shown.Clear(); rig.Moved.Clear(); rig.Enabled.Clear(); rig.Activated.Clear(); rig.Disabled.Clear(); rig.Holds.Clear(); rig.PalmAt.Clear(); rig.HoldOf.Clear();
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
            // 3.4: aimed at the hand on the held item. The game draws the posed hand at the grab point (HandAnimator puts the
            // pose's wrist in the grab point's frame), so the hand is where the item is, wherever the desktop rig's hold has
            // pulled it; 3.3 aimed at the unanimated palm, which on the desktop rig lies at the untracked hand's rest spot,
            // and photographed bare ground. The camera moves with the item.
            var gp = hand.IsHoldingSomething ? hand.grabInfo.grabPoint : null;
            Vector3 focus = hand.animator.GetUnanimatedPalmPosition(); Transform follow = null; Vector3 center = focus;
            if (gp != null)
            {
                focus = gp.transform.TransformPoint(gp.GetPalmHoldPose(hand.xrHand).position);
                follow = gp.transform;
                var item = gp.GetComponentInParent<F45Grabbable>();
                if (item != null) center = LevelBuilder.ColliderBounds(item.gameObject).center;
                else if (gp.GetComponentInParent<Rigidbody>() != null) center = gp.GetComponentInParent<Rigidbody>().worldCenterOfMass;
            }
            var outDir = focus - center; outDir.y = 0f; outDir = outDir.sqrMagnitude > 1e-6f ? outDir.normalized : Vector3.forward;
            var sideDir = Vector3.Cross(Vector3.up, outDir);
            Vector3 Above(Vector3 c) { if (b.GroundBelow(c, out var gy) && c.y < gy + 0.12f) c.y = gy + 0.12f; return c; }
            yield return StartCoroutine(Picture(b, $"grip_{id}_a", Above(focus + outDir * 0.34f + sideDir * 0.14f + Vector3.up * 0.16f), focus, 45f, mask, follow));
            yield return StartCoroutine(Picture(b, $"grip_{id}_b", Above(focus + outDir * 0.22f - sideDir * 0.30f + Vector3.up * 0.26f), focus, 45f, mask, follow));
            Log($"grip pictures {id}: aimed at {(gp != null ? $"the hand on the held item ({gp.name})" : "the palm (nothing held)")} at {focus}");
            foreach (var r in rig.Shown) if (r != null) r.enabled = false;
            rig.Shown.Clear();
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
                  "; standee and clay thrower: free hold (no single sensible grip)");
            foreach (var e in gr.Events.ToList()) Log("grips log: " + e);
            // 4.3: the pots' built-in hand poses (none of them has a file in the self-test's config folder): the body pose,
            // both hands, in the computed pose's asset; the rim pose, the left hand from the resource and the right its
            // mirror image across the grab point's local z plane (the pot's radial plane), in the group's own asset
            {
                var sb = new System.Text.StringBuilder(); bool ok = true; int n = 0;
                foreach (var id in new[] { "ClayPotSmall", "ClayPotLarge" })
                {
                    var pot = b.Grabbables.FirstOrDefault(x => x != null && x.PropId == id && x.GripPoints.Count > 0);
                    if (pot == null) { ok = false; sb.Append($"{id}: none with grab points in this level; "); continue; }
                    n++;
                    string bn = id + "_Body", rn = id + "_Rim";
                    bool bFile = File.Exists(Path.Combine(PoseFiles.Folder, bn + ".json")), rFile = File.Exists(Path.Combine(PoseFiles.Folder, rn + ".json"));
                    PoseFiles.TargetState(bn, out var bAsset, out var bFromFile, out var bFromBuiltIn);
                    var bodyGps = pot.GripPoints.Where(g => g != null && PotBodyGrip.Parse(g.name, out _, out _)).ToList();
                    bool bodyOk; string bNote;
                    if (bFile) { bodyOk = bFromFile; bNote = "a file in the config folder is used instead"; }
                    else
                    {
                        bool has = PoseFiles.BuiltIn(bn, 0, out var bd);
                        bool same = SamePose(bAsset, bd, out bNote);
                        bodyOk = has && bFromBuiltIn && same && bodyGps.Count > 0 && bodyGps.All(g => g.mainPose == bAsset);
                        bNote = $"built in {has}, used {bFromBuiltIn}, {bodyGps.Count} grab points on {(bAsset != null ? bAsset.name : "none")}: {bNote}";
                    }
                    PoseFiles.GroupState(rn, out var own, out _, out var axis, out var rFromFile, out var rFromBuiltIn, out _);
                    var rimGps = pot.GripPoints.Where(g => g != null && g.name.Length > 9 && g.name.StartsWith("F45 grip ", StringComparison.Ordinal) && char.IsDigit(g.name[9])).ToList();
                    bool rimOk; string rNote;
                    if (rFile) { rimOk = rFromFile; rNote = "a file in the config folder is used instead"; }
                    else
                    {
                        bool has = PoseFiles.BuiltIn(rn, 2, out var rd);
                        bool same = SamePose(own, rd, out rNote);
                        bool leftOnly = rd != null && rd.HadLeft && !rd.HadRight;
                        rimOk = has && leftOnly && axis == 2 && rFromBuiltIn && same && rimGps.Count > 0 && rimGps.All(g => g.mainPose == own);
                        rNote = $"built in {has} (left hand only {leftOnly}), mirror plane local {"xyz"[Mathf.Clamp(axis, 0, 2)]}, used {rFromBuiltIn}, {rimGps.Count} grab points on {(own != null ? own.name : "none")}: right hand as the left's z-plane mirror, {rNote}";
                    }
                    ok &= bodyOk && rimOk;
                    sb.Append($"{id}: body {(bodyOk ? "ok" : "WRONG")} ({bNote}); rim {(rimOk ? "ok" : "WRONG")} ({rNote}); ");
                }
                Check("the clay pots hold with their built-in hand poses (the body's both hands, the rim's left hand and its z-plane mirror)", ok && n == 2, sb.ToString());
            }

            var hands = new[] { right, left };
            var rig = new HandRig();
            yield return StartCoroutine(PrepareHands(b, hands, rig));
            Log("grips: the hands for these checks: " + rig.Note);
            placedPalms = rig.PalmAt;
            Check("the desktop hands stay where the test puts them (for the grip measurements)", rig.NotPlaced == null,
                  rig.NotPlaced ?? string.Join("; ", hands.Select(h => $"{h.xrHand} palm at {h.animator.GetUnanimatedPalmPosition()}, put at {rig.PalmAt[h]}")));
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
                    // 3.3: no collision damage while the test moves it (3.2's run broke both pots here: the desktop hold
                    // target is far off, and the pot hit the ground); the shot and drop checks run unprotected
                    Protect(g, true);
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
                    Protect(g, false);
                    string detail = $"{g.name}, borrowed from {st.Item} ({st.Source.name}), pose asset {poseName}; after {GripSettle:0.0} s: " +
                          $"direct grab, right hand: {direct.Dist * 1000f:0.0} mm / {direct.Angle:0.0} deg (game's item {(haveStick ? $"{stick.direct.Dist * 1000f:0.0} mm / {stick.direct.Angle:0.0} deg" : "not measured")}; limit {dLimD * 1000f:0.0} mm / {aLimD:0.0} deg); " +
                          $"distance grab, left hand: {dist.Dist * 1000f:0.0} mm / {dist.Angle:0.0} deg (game's item {(haveStick ? $"{stick.dist.Dist * 1000f:0.0} mm / {stick.dist.Angle:0.0} deg" : "not measured")}; limit {dLimR * 1000f:0.0} mm / {aLimR:0.0} deg); " +
                          $"the mod's distance-grab pull stepped aside: {stepAside}. Direct: {direct}. Distance: {dist}";
                    // 4.3: with no measuring stick for this pose (its game item was not held in its pose, or the hands were
                    // not where the test put them) the prop is not judged: its numbers are logged, no check is recorded
                    if (!haveStick)
                    {
                        Log($"not measured: {id} is held by its grab point (direct and distance grab): the measuring stick for {poseName} did not pass (its check says why); {detail}");
                        continue;
                    }
                    Check($"{id} is held by its grab point (direct and distance grab)", direct.Within(dLimD, aLimD) && dist.Within(dLimR, aLimR) && stepAside, detail);
                }

                // ---- 3.1: the grips are built in (the values the user tuned in the headset); the dev-only settings file is gone
                {
                    var sb = new System.Text.StringBuilder(); bool same = true; int n = 0;
                    foreach (var r in F45Grips.Recipes)
                    {
                        var g = b.Grabbables.FirstOrDefault(x => x != null && x.PropId == r.Id && !x.Broken && x.isActiveAndEnabled && x.GripPoints.Count > 0);
                        if (g == null) continue;
                        n++;
                        float S = g.transform.lossyScale.x; if (Mathf.Abs(S) < 1e-4f) S = 1f;
                        var gpt = g.GripPoints[0].transform;
                        Vector3 pos = gpt.localPosition * S; Quaternion rot = gpt.localRotation;
                        float dp = (pos - r.Position).magnitude, da = Quaternion.Angle(rot, Quaternion.Euler(r.Euler));
                        int want = F45Grips.GripCount(r);
                        bool ok = dp < 0.0005f && da < 0.5f && g.GripPoints.Count == want;
                        same &= ok;
                        sb.Append($"{r.Id}: grab point 0 at {PropShape.Fmt(pos)} m, rotation {rot.eulerAngles} (built in {PropShape.Fmt(r.Position)}, {r.Euler}: {dp * 1000f:0.0} mm, {da:0.0} deg), {g.GripPoints.Count} grab points (built in {want}); ");
                    }
                    Check("the grips are the built-in values (the user's tuned grips)", same && n > 0, sb.ToString());
                    // no settings file is written; one left by an older version stays as it was (never read)
                    string old = Path.Combine(Plugin.PluginDir ?? ".", "Friendly45Range.grips.json");   // the file of 3.1 and earlier, under the old name
                    bool exists = File.Exists(old);
                    var started = System.Diagnostics.Process.GetCurrentProcess().StartTime.ToUniversalTime();
                    bool untouched = !exists || File.GetLastWriteTimeUtc(old) < started;
                    Check("no grips file is created or changed in the plugin folder", untouched,
                          exists ? $"a file from an older version is there, last written {File.GetLastWriteTimeUtc(old):u} (this run started {started:u}): left alone, not read" : "none there");
                }
                yield return StartCoroutine(OldDistanceGrab(b, left, "a free-hold prop (no built-in grip)"));
                yield return StartCoroutine(GripChoiceChecks(b, right, left));

                // ---- breaking a held prop releases the hand. 3.4: a pot held by its rim grip through the
                // same short, protected grab as the choice checks: 3.3 used the long direct grab (the prop brought 3 cm in
                // front of the palm, 2 s settle, unprotected), in which the desktop rig's far-off hold target dragged the
                // pot away so that the hand no longer held it when the shot came ("held: False"); check "... a pot held by
                // a side grip still breaks when shot" (the short grab) held it and passed
                var pot = b.Grabbables.FirstOrDefault(x => x != null && (x.PropId == "ClayPotSmall" || x.PropId == "ClayPotLarge") && !x.Broken && x.isActiveAndEnabled && x.GripPoints.Count > 0 && !x.Interactable.IsBeingHeld);
                if (pot != null)
                {
                    var m = new GripMeasure(); Footlong.GrabPoint gotB = null;
                    Protect(pot, true);
                    yield return StartCoroutine(ChooseAndMeasure(pot, pot.GripPoints[0], right, m, x => gotB = x, 0.4f));
                    bool brokeEarly = pot.Broken;
                    Protect(pot, false);
                    bool heldBefore = right.IsHoldingSomething && right.HoldingInteractable == pot.Interactable;
                    var col = pot.GetComponentsInChildren<Collider>(false).FirstOrDefault(c => c.GetComponent<F45HitRelay>() != null);
                    if (col != null) Shoot(col, col.bounds.center + Vector3.up * 2f + Vector3.forward * 1f, 0.0149f, 253f);
                    yield return StartCoroutine(WaitGame(0.3f, 5f));
                    bool released = !(right.IsHoldingSomething && right.HoldingInteractable == pot.Interactable);
                    Check("breaking a held prop (with a grab point) releases the hand", heldBefore && pot.Broken && released,
                          $"{pot.name} held by {(gotB != null ? gotB.name : "none")}: {heldBefore} (broken before the shot: {brokeEarly}); a .45 ball through the hit relay: broken {pot.Broken}; hand released {released} (holding {(right.IsHoldingSomething ? right.HoldingInteractable?.name : "nothing")})");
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
                placedPalms = null;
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
