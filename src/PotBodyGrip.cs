// 4.3: the clay pots held by their body, as H3VR holds them (notes/DESIGN.md, "Pots held by the body").
// Until 4.2 the pots' "side" grab points were the bowl's hold moved to the rim (Revision 3.3): its palm point sat 24 to
// 25 mm in from the rim's outer edge and 55 to 56 mm below its top, the glove fit moved it 15 mm up and 10 mm out, and
// the thumb hooked over the rim. A hand that closed on the pot's side was given that grip (the self-test's direct grab
// from the side chose "F45 grip side 3" and "side 4"), and the pot was pulled up until its rim sat in the hand. So every
// grab held the rim.
// Now the side grab points are on the body. The hand pose is the game's own relaxed hand (HandPose.Default) laid on the
// outer wall: the palm on the wall, the thumb up along it, the fingers around the pot, each finger joint bent (about the
// bone's own flexing axis) so that it sits 11 mm from the wall, the thumb's joints the same way. It is built per pot size
// from the pot's measured profile, as a HandPoseAsset of the mod's own. Each hand has its own grab points (16 around
// the pot, Right or Left only), placed where that hand's hover point is when it holds the pot, so the game's choice
// (InteractionHand.GetBestGrabPoint: the distance from the hand's hover point) finds them where the hand is. They are
// "Edge" grab points along the wall's slant: the hand holds the pot at the height it took it (GrabPoint.AlignShapeOffset
// slides the hold along the line), within the middle half of the wall.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Footlong;
using UnityEngine;

namespace F45Redux
{
    internal static class PotBodyGrip
    {
        internal const int Copies = 16;                 // per hand, around the pot
        internal const string Prefix = "F45 grip side ";  // "F45 grip side R 0" .. "F45 grip side L 15" (the self-test reads "side")
        // the hover point in the unanimated palm's frame, as the hands report it (Revision 3.5: right, left)
        internal static readonly Vector3[] DefaultHover = { new Vector3(0.0237f, -0.0078f, -0.0096f), new Vector3(-0.0238f, -0.0076f, -0.0092f) };
        const float BoneClear = 0.012f, FingerClear = 0.011f;     // bone centers from the wall: the palm's, the fingers'
        static readonly int[] Parent = { 1, -1, 1, 2, 3, 4, 1, 6, 7, 8, 9, 1, 11, 12, 13, 14, 1, 16, 17, 18, 19, 1, 21, 22, 23, 24 };
        static readonly int[] Rigid = { 2, 6, 7, 11, 12, 16, 17, 21, 22 };

        internal sealed class Result
        {
            public HandPoseAsset Asset;
            public readonly Vector3[] Pos = new Vector3[2];               // copy 0's grab point, per hand (0 right, 1 left), prop frame, meters
            public readonly Quaternion[] Rot = new Quaternion[2];
            public Vector3 Normal, Up;                                     // copy 0's wall normal and the wall's slant upward
            public float Length;                                           // the slide along Up, meters
            public string Note;
            public HandPoseAsset Computed;   // the computed pose, kept for the glove fit when a pose file replaces Asset's (PoseFiles)
        }

        static readonly Dictionary<string, Result> cache = new Dictionary<string, Result>();

        internal static string Name(int hand, int k) => Prefix + (hand == 0 ? "R " : "L ") + k;

        internal static bool Parse(string name, out int hand, out int k)
        {
            hand = -1; k = -1;
            if (name == null || !name.StartsWith(Prefix, StringComparison.Ordinal) || name.Length < Prefix.Length + 3) return false;
            char c = name[Prefix.Length];
            hand = c == 'R' ? 0 : c == 'L' ? 1 : -1;
            return hand >= 0 && name[Prefix.Length + 1] == ' ' && int.TryParse(name.Substring(Prefix.Length + 2), out k);
        }

        static Footlong.Input.XRHand HandOf(int h) => h == 0 ? Footlong.Input.XRHand.Right : Footlong.Input.XRHand.Left;

        /// <summary>world positions and rotations of a pose's 26 bones (its wrist, bone 1, where the pose has it)</summary>
        static void World(HandPose p, Vector3[] wp, Quaternion[] wq)
        {
            var done = new bool[26];
            void W(int i)
            {
                if (done[i]) return;
                int par = Parent[i];
                if (par < 0) { wp[i] = p.bonePositions[i]; wq[i] = p.boneRotations[i]; }
                else { W(par); wp[i] = wp[par] + wq[par] * p.bonePositions[i]; wq[i] = wq[par] * p.boneRotations[i]; }
                done[i] = true;
            }
            for (int i = 0; i < 26; i++) W(i);
        }

        /// <summary>a point's distance outside the pot's outer wall (prop frame, meters; negative inside it)</summary>
        static float Clear(PropShape s, Vector3 p)
        {
            var d = p / s.Scale - s.Center;
            float a = Vector3.Dot(d, s.Axis), r = (d - a * s.Axis).magnitude;
            return (r - s.OuterAt(a)) * s.Scale;
        }

        /// <summary>the body grip of one pot size: its hand pose (both hands) and copy 0's grab points; null when the pot
        /// has no wall to hold</summary>
        internal static Result Build(PropShape s, string id)
        {
            if (s == null || s.Kind != GripKind.PotRim || s.Outer.Count < 2) return null;
            if (cache.TryGetValue(id, out var have) && have.Asset != null) return have;
            float S = s.Scale, lo = s.Lo, foot = 2f * s.WallA - s.Lo;            // WallA is the middle of lo..foot
            if (foot - lo < 1e-4f) return null;
            float aMid = s.WallA, half = 0.25f * (foot - lo);                       // the hold slides over the middle half of the wall
            Vector3 Y = s.Axis, U = s.Side;
            var n = (U - s.WallSlope * Y).normalized;                               // the wall's outward normal (it widens upward)
            var up = (Y + s.WallSlope * U).normalized;                              // up along the wall
            Vector3 WallPoint(float a) => S * (s.Center + a * Y + s.OuterAt(a) * U);
            var wMid = WallPoint(aMid);
            var wTop = WallPoint(aMid + half);                                      // fingers bent for the flattest part they hold
            var r = new Result { Normal = n, Up = up, Length = 2f * (wTop - wMid).magnitude };
            var asset = ScriptableObject.CreateInstance<HandPoseAsset>();
            asset.name = "F45_" + id + "_Body";
            asset.hideFlags = HideFlags.DontUnloadUnusedAsset;
            var notes = new List<string>();
            var wp = new Vector3[26]; var wq = new Quaternion[26];
            for (int h = 0; h < 2; h++)
            {
                var hand = HandOf(h);
                var pose = HandPose.Default(hand);
                pose.bonePositions[1] = Vector3.zero; pose.boneRotations[1] = Quaternion.identity;
                World(pose, wp, wq);
                Vector3 Mean(params int[] ix) { var m = Vector3.zero; foreach (var i in ix) m += wp[i]; return m / ix.Length; }
                var meta = Mean(6, 11, 16, 21); var prox = Mean(7, 12, 17, 22); var tips = Mean(10, 15, 20, 25);
                var f = (prox - meta).normalized;                                   // along the palm toward the fingers
                var p = tips - prox; p = (p - Vector3.Dot(p, f) * f).normalized;    // the palm's side (the fingers curl that way)
                var t = wp[3] - meta;                                               // toward the thumb
                // the palm on the wall: palm side into the wall, thumb up along it, fingers around the pot
                var qs = Quaternion.LookRotation(f, p);
                Quaternion R = Quaternion.identity;
                foreach (float sg in new[] { 1f, -1f })
                {
                    var fd = sg * Vector3.Cross(-n, up);
                    R = Quaternion.LookRotation(fd, -n) * Quaternion.Inverse(qs);
                    if (Vector3.Dot(R * t, up) > 0f) break;
                }
                var c = 0.5f * (meta + prox);
                pose.boneRotations[1] = R;
                pose.bonePositions[1] = wTop + n * BoneClear - R * c;
                for (int it = 0; it < 3; it++)
                {
                    World(pose, wp, wq);
                    float mc = Rigid.Min(i => Clear(s, wp[i]));
                    if (mc < BoneClear - 1e-4f) pose.bonePositions[1] += n * (BoneClear - mc);
                }
                // each finger joint bent so the next joint sits FingerClear from the wall (proximal to distal)
                void Fit(int[] chain, Vector3[] axes, int from, int to, int step)
                {
                    for (int k = 0; k + 1 < chain.Length; k++)
                    {
                        int b = chain[k], ch = chain[k + 1];
                        var bas = pose.boneRotations[b];
                        float best = float.MaxValue; Quaternion bq = bas;
                        foreach (var ax in axes)
                            for (int d = from; d <= to; d += step)
                            {
                                var q = bas * Quaternion.AngleAxis(d, ax);
                                pose.boneRotations[b] = q;
                                World(pose, wp, wq);
                                float cost = Mathf.Abs(Clear(s, wp[ch]) - FingerClear) * 1000f + 0.02f * Mathf.Abs(d);
                                if (cost < best) { best = cost; bq = q; }
                            }
                        pose.boneRotations[b] = bq;
                    }
                }
                var flex = new[] { Vector3.right };
                Fit(new[] { 7, 8, 9, 10 }, flex, -60, 100, 1);
                Fit(new[] { 12, 13, 14, 15 }, flex, -60, 100, 1);
                Fit(new[] { 17, 18, 19, 20 }, flex, -60, 100, 1);
                Fit(new[] { 22, 23, 24, 25 }, flex, -60, 100, 1);
                Fit(new[] { 2, 3, 4, 5 }, new[] { Vector3.right, Vector3.up, Vector3.forward }, -60, 60, 2);
                // the hand at the middle of the slide
                pose.bonePositions[1] += wMid - wTop;
                World(pose, wp, wq);
                float worst = float.MaxValue; int wi = 1;
                for (int i = 1; i < 26; i++) { float cl = Clear(s, wp[i]); if (cl < worst) { worst = cl; wi = i; } }   // bone 0 is the grip point, not a joint
                var palmQ = pose.GetPalmRotation(); var palmP = pose.GetPalmPosition();
                var hov = F45Grips.HoverKnown[h] ? F45Grips.HoverOffset[h] : DefaultHover[h];
                var g = palmP + palmQ * hov;                                         // the grab point: the hover point while held
                var gq = Quaternion.LookRotation(up, n);                             // forward: the slide (Edge shape), up: out of the wall
                r.Pos[h] = g; r.Rot[h] = gq;
                var gi = Quaternion.Inverse(gq);
                pose.bonePositions[1] = gi * (pose.bonePositions[1] - g);
                pose.boneRotations[1] = gi * pose.boneRotations[1];
                if (h == 0) asset.rightHandPose = pose; else asset.leftHandPose = pose;
                notes.Add($"{(h == 0 ? "right" : "left")} hand: nearest joint {worst * 1000f:0.0} mm from the wall ({F45Grips.BoneName(wi)}), fingertips {string.Join("/", new[] { 10, 15, 20, 25 }.Select(i => (Clear(s, wp[i]) * 1000f).ToString("0")).ToArray())} mm, thumb tip {Clear(s, wp[5]) * 1000f:0} mm, wrist {Clear(s, wp[1]) * 1000f:0} mm off it");
            }
            r.Asset = asset;
            r.Computed = HandPoseFiles.HandPoseFile.ToAsset(HandPoseFiles.HandPoseFile.FromAsset(asset, asset.name), asset.name + "_Computed");
            PoseFiles.Register(id + "_Body", asset);     // a pose file of that name replaces the pose (both hands), also while held
            r.Note = $"held by the body: {Copies} grab points per hand around the pot, the hold sliding {r.Length * 1000f:0} mm along the wall around {(aMid - lo) / (s.Hi - lo):P0} of the height " +
                     $"(wall radius {s.OuterAt(aMid) * S * 1000f:0} mm there); the game's relaxed hand laid on the wall, fingers bent to {FingerClear * 1000f:0} mm from it: {string.Join("; ", notes.ToArray())}";
            cache[id] = r;
            return r;
        }

        static readonly FieldInfo fShape = typeof(GrabPoint).GetField("shape", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        static readonly FieldInfo fLength = typeof(GrabPoint).GetField("shapeLength", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        static readonly FieldInfo fFlip = typeof(GrabPoint).GetField("shapeAllowFlip", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        static readonly FieldInfo fSlide = typeof(GrabPoint).GetField("shapeAllowSliding", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        static readonly FieldInfo fRound = typeof(GrabPoint).GetField("shapeRotationRounding", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);

        /// <summary>a grab point made from the template (the bowl's: its grip sound) turned into a body grip for one hand</summary>
        internal static void Setup(GrabPoint gp, Result r, int hand)
        {
            if (gp == null || r == null) return;
            gp.mainPose = r.Asset;
            gp.alternatePoses = new GrabPoint.AlternatePose[0];
            gp.allowHandedness = hand == 0 ? Player.Handedness.Right : Player.Handedness.Left;
            gp.rotationWeighting = true;
            gp.grabDistanceMul = 1f;
            gp.twoHandGrabAllowed = false;
            try
            {
                fShape?.SetValue(gp, Enum.ToObject(fShape.FieldType, (int)GrabPoint.Shapes.Edge));
                fLength?.SetValue(gp, r.Length);
                fFlip?.SetValue(gp, false);
                fSlide?.SetValue(gp, false);
                fRound?.SetValue(gp, 0);
            }
            catch (Exception) { }
        }

        /// <summary>the body grips moved by the glove fit (an offset along copy 0's wall normal, turned with each copy)</summary>
        internal static int Reposition(IEnumerable<F45Grabbable> props, string id, GripSetting st)
        {
            int n = 0;
            foreach (var g in props)
            {
                if (g == null || g.PropId != id) continue;
                float S = Mathf.Abs(g.transform.lossyScale.x) > 1e-4f ? g.transform.lossyScale.x : 1f;
                foreach (var gp in g.GripPoints)
                {
                    if (gp == null || !Parse(gp.name, out var h, out var k)) continue;
                    var around = Quaternion.AngleAxis(360f * k / Copies, st.Axis);
                    gp.transform.localPosition = around * (st.Body.Pos[h] + st.BodyOff) / S;
                    gp.transform.localRotation = around * st.Body.Rot[h];
                    n++;
                }
            }
            return n;
        }

        /// <summary>the glove's skin posed with the body grip, in the grab point's frame (as F45Grips.SkinInPose)</summary>
        static List<Vector3> Skin(Gloves gl, Footlong.Input.XRHand hand, HandPoseAsset asset)
        {
            var pose = asset != null ? asset.GetHandPose(hand) : null;
            var bones = gl.GetBones(hand);
            var root = gl.GetRoot(hand);
            if (pose == null || bones == null || bones.Length < 26 || root == null || bones[1] == null || bones[1].parent == null) return null;
            var lp = new Vector3[26]; var lq = new Quaternion[26];
            for (int i = 0; i < 26; i++) { if (bones[i] == null) return null; lp[i] = bones[i].localPosition; lq[i] = bones[i].localRotation; }
            var mesh = new Mesh(); var outp = new List<Vector3>();
            try
            {
                for (int i = 0; i < 26; i++) bones[i].SetLocalPositionAndRotation(pose.bonePositions[i], pose.boneRotations[i]);
                var space = bones[1].parent;
                foreach (var smr in root.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                {
                    if (smr == null || smr.sharedMesh == null) continue;
                    smr.BakeMesh(mesh, false);
                    var M = Matrix4x4.TRS(smr.transform.position, smr.transform.rotation, Vector3.one);
                    foreach (var v in mesh.vertices) outp.Add(space.InverseTransformPoint(M.MultiplyPoint3x4(v)));
                }
            }
            finally
            {
                for (int i = 0; i < 26; i++) bones[i].SetLocalPositionAndRotation(lp[i], lq[i]);
                UnityEngine.Object.Destroy(mesh);
            }
            return outp.Count > 0 ? outp : null;
        }

        /// <summary>the body grips fitted to the glove the player wears: both hands' skin, at the middle and both ends of
        /// the slide, measured against the pot's shell; the grips move along the wall's normal (10 mm in to 25 mm out) to
        /// the place nearest the wall where no skin is more than 1 mm in it. Returns the offset (prop frame) and a note.</summary>
        internal static (Vector3 off, string note) Fit(Gloves gl, GripSetting st, PropShape shape)
        {
            var r = st.Body;
            // 4.3: the pose the game draws on these grab points: the pose file's or the built-in pose when there is one
            // (copied into Asset), else the computed one. Until 4.3.0's self-test this fitted the computed pose (Computed)
            // while the hand drawn was the built-in pose: the fit reported the small pot's skin 1.0 mm and the large pot's
            // 0.4 mm into the wall, and the drawn glove's little finger was 3.9 mm and 6.2 mm in. A pose file that changes
            // while the level is up does not move the grab points again (the fit runs once per glove)
            var fitPose = r.Asset ?? r.Computed;
            var skin = new[] { Skin(gl, Footlong.Input.XRHand.Right, fitPose), Skin(gl, Footlong.Input.XRHand.Left, fitPose) };
            if (skin[0] == null || skin[1] == null) return (st.BodyOff, "the glove's skin could not be posed; body grips left as they are");
            var slides = new[] { 0f, -0.5f * r.Length, 0.5f * r.Length };
            var near = new List<Vector3>();
            for (int h = 0; h < 2; h++)
                foreach (var v in skin[h])
                {
                    var q = r.Pos[h] + r.Rot[h] * v;
                    foreach (var sl in slides) { var w = q + r.Up * sl; if (F45Grips.ShellDepth(shape, w, 0.03f) > 0f) near.Add(w); }
                }
            float Depth(float o, int stride, out Vector3 at)
            {
                float worst = 0f; at = Vector3.zero;
                for (int i = 0; i < near.Count; i += stride) { var w = near[i] + r.Normal * o; float d = F45Grips.ShellDepth(shape, w); if (d > worst) { worst = d; at = w; } }
                return worst;
            }
            float d0 = Depth(0f, 1, out var at0);
            float bestO = 0f, bestD = float.MaxValue;
            for (float o = -0.010f; o <= 0.0251f; o += 0.001f)
            {
                float d = Depth(o, 3, out _);
                if (d <= 0.001f) { bestO = o; bestD = d; break; }
                if (d < bestD) { bestD = d; bestO = o; }
            }
            bestD = Depth(bestO, 1, out var at1);
            string where0 = d0 > 0f ? F45Grips.ShellWhere(shape, at0) : "nowhere", where1 = bestD > 0f ? F45Grips.ShellWhere(shape, at1) : "nowhere";
            string which = ReferenceEquals(fitPose, r.Computed) ? "the computed pose" : $"the pose in use ({fitPose.name}, the built-in or a file's when there is one)";
            return (r.Normal * bestO, $"glove skin ({skin[0].Count}/{skin[1].Count} vertices) in {which} on the body grips, at the middle and both ends of the slide: deepest {d0 * 1000f:0.0} mm in the pot's shell ({where0}) as built; " +
                                       $"moved {bestO * 1000f:0} mm {(bestO >= 0f ? "out" : "in")} along the wall's normal (the nearest place with at most 1 mm): deepest now {bestD * 1000f:0.0} mm ({where1})");
        }
    }
}
