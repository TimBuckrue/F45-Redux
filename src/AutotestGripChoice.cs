// Self-test, 3.1: which grab point the game chooses for the 10-inch plate's two faces and for the pots' rim and wall
// grips, how far the hand's bones go into a palmed pot's wall, and that a palmed pot still breaks when dropped.
// The test does not move the hand (the desktop rig's hands are not reliable to pose): it puts the prop so that the grab
// point under test has its hold pose exactly at the hand's palm, then lets the game choose with its own grab
// (InteractionHand.ForceGrab with no grab point: GetBestGrabPoint, distance from the hand's hover point weighted by the
// palm's rotation, GrabPoint.rotationWeighting).
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace Friendly45Range
{
    public partial class Autotest
    {
        /// <summary>puts the prop so that `gp`'s hold pose for this hand is at the hand's palm</summary>
        static void PlaceForGrip(F45Grabbable g, Footlong.GrabPoint gp, Footlong.InteractionHand hand)
        {
            var hp = gp.GetPalmHoldPose(hand.xrHand);
            var palmPos = hand.animator.GetUnanimatedPalmPosition();
            var palmRot = hand.animator.GetUnanimatedPalmRotation();
            var gpRot = palmRot * Quaternion.Inverse(hp.rotation);
            var gpPos = palmPos - gpRot * hp.position;
            var propRot = gpRot * Quaternion.Inverse(gp.transform.localRotation);
            var propPos = gpPos - propRot * Vector3.Scale(gp.transform.localPosition, g.transform.lossyScale);
            bool kin = g.RB.isKinematic;
            g.RB.isKinematic = true;
            g.RB.position = propPos; g.RB.rotation = propRot; g.transform.SetPositionAndRotation(propPos, propRot);
            g.RB.isKinematic = kin;
            if (!kin) { g.RB.linearVelocity = Vector3.zero; g.RB.angularVelocity = Vector3.zero; }
            Physics.SyncTransforms();
        }

        static readonly System.Reflection.FieldInfo hoverField = typeof(Footlong.InteractionHand).GetField("hoverPos", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public);
        string LastScores = "";

        /// <summary>the game's score (GetBestGrabPoint: distance from the hover point to the grab point x up to 1.25 for the
        /// palm's rotation x grabDistanceMul; the smallest wins) of the grip under test and of its two best rivals</summary>
        static string ScoresText(F45Grabbable g, Footlong.GrabPoint want, Footlong.InteractionHand hand)
        {
            try
            {
                var hover = hand.HoverPosition;
                var palm = hand.animator.GetUnanimatedPalmRotation();
                var list = new List<(string n, float s, float d, float f, float mul)>();
                foreach (var gp in g.GripPoints)
                {
                    if (gp == null || !gp.isActiveAndEnabled) continue;
                    float d = (hover - gp.transform.position).magnitude, f = 1f;
                    if (gp.rotationWeighting && gp.mainPose != null)
                    {
                        float c = Mathf.Abs(Quaternion.Dot(palm, gp.transform.rotation * gp.mainPose.GetHandPose(hand.xrHand).GetPalmRotation()));
                        float ang = c >= 0.999999f ? 0f : 2f * Mathf.Acos(Mathf.Min(1f, c)) * Mathf.Rad2Deg;
                        f = 1f + 0.25f * Mathf.Clamp01(ang / 180f);
                    }
                    list.Add((gp.name, d * f * gp.grabDistanceMul, d, f, gp.grabDistanceMul));
                }
                var best = list.OrderBy(x => x.s).ToList();
                var self = list.FirstOrDefault(x => x.n == want.name);
                return $"scores (distance x rotation x multiplier): {want.name} {self.s * 1000f:0} ({self.d * 1000f:0} mm x {self.f:0.00} x {self.mul:0.00}); best " +
                       string.Join(", ", best.Where(x => x.n != want.name).Take(2).Select(x => $"{x.n} {x.s * 1000f:0} ({x.d * 1000f:0} x {x.f:0.00} x {x.mul:0.00})"));
            }
            catch (Exception e) { return "scores: " + e.Message; }
        }

        /// <summary>the game's own grab with the prop placed for `gp`: which grab point it chose, and how well it is held</summary>
        IEnumerator ChooseAndMeasure(F45Grabbable g, Footlong.GrabPoint gp, Footlong.InteractionHand hand, GripMeasure m, Action<Footlong.GrabPoint> chosen, float settle = 0.4f)
        {
            try { if (hand.IsHoldingSomething) hand.ForceDrop(); } catch (Exception) { }
            Footlong.GrabPoint got = null;
            Transform hv = hoverField != null ? hoverField.GetValue(hand) as Transform : null;
            Vector3 hvLocal = hv != null ? hv.localPosition : Vector3.zero;
            try
            {
                hand.doNotDrop.Set(6f);
                PlaceForGrip(g, gp, hand);
                // 3.5: the game measures from the hand's hover point. It is left where the hand has it (3.4's run measured it
                // 27 mm from the palm on the desktop rig, mirrored between the hands: the hand's own offset, which
                // F45Grips.TrackHover reads). 3.4 put it at the palm, and with it there the small pot's rim grips each
                // lose to their neighbor (46 vs 29 mm), which with the hand's real offset they do not (37 vs 40 mm). Only a
                // hover point more than 25 cm from the palm (an untracked rig) is put at the palm.
                if (hv != null && (hv.position - hand.animator.GetUnanimatedPalmPosition()).magnitude > 0.25f) hv.position = hand.animator.GetUnanimatedPalmPosition();
                else hv = null;
                LastScores = ScoresText(g, gp, hand);
                hand.ForceGrab(g.Interactable, null, Footlong.InteractionHand.GrabInput.Grip);
                got = hand.grabInfo.grabPoint;
            }
            catch (Exception e) { m.Error = e.GetType().Name + ": " + e.Message; }
            finally { if (hv != null) hv.localPosition = hvLocal; }
            chosen(got);
            float g0 = Time.time, r0 = Time.realtimeSinceStartup;
            while (Time.time - g0 < settle && Time.realtimeSinceStartup - r0 < 5f) { yield return new WaitForFixedUpdate(); yield return null; }
            if (m.Error == null) Measure(hand, TargetOf(g), m);
        }

        /// <summary>how far the drawn glove's skin goes into a pot's shell (wall, rim, base): every vertex of the glove's
        /// skinned meshes as drawn this frame (BakeMesh); the pose bone nearest the deepest, the surface it is under, and
        /// how many vertices were read. 3.6: the glove's own meshes (Gloves.GetRoot); 3.5 baked the hand objects'
        /// renderers, which are not the drawn glove, read no vertex near the pot, and reported 0 mm ("nearest bone none")</summary>
        static (float worst, string bone, int verts, string where) Penetration(F45Grabbable pot, PropShape s, Footlong.InteractionHand hand, float unused)
        {
            float worst = 0f; Vector3 at = Vector3.zero; int n = 0;
            float S = Mathf.Abs(pot.transform.lossyScale.x) > 1e-4f ? pot.transform.lossyScale.x : 1f;
            var gl = hand.animator != null ? hand.animator.WearingGloves : null;
            var root = gl != null ? gl.GetRoot(hand.xrHand) : null;
            var mesh = new Mesh();
            try
            {
                if (root != null)
                    foreach (var r in root.GetComponentsInChildren<SkinnedMeshRenderer>(false))
                    {
                        if (r == null || r.sharedMesh == null || !r.enabled) continue;
                        r.BakeMesh(mesh, false);
                        var M = Matrix4x4.TRS(r.transform.position, r.transform.rotation, Vector3.one);
                        foreach (var v in mesh.vertices)
                        {
                            n++;
                            var w = M.MultiplyPoint3x4(v);
                            float d = F45Grips.ShellDepth(s, pot.transform.InverseTransformPoint(w) * S);
                            if (d > worst) { worst = d; at = w; }
                        }
                    }
            }
            finally { Destroy(mesh); }
            string which = "none", where = "-";
            if (worst > 0f && gl != null)
            {
                var bones = gl.GetBones(hand.xrHand);
                float bd = float.MaxValue;
                for (int i = 0; bones != null && i < bones.Length; i++)
                    if (bones[i] != null && (bones[i].position - at).sqrMagnitude < bd) { bd = (bones[i].position - at).sqrMagnitude; which = F45Grips.BoneName(i); }
                where = F45Grips.ShellWhere(s, pot.transform.InverseTransformPoint(at) * S);
            }
            return (worst, which, n, where);
        }

        static void Protect(F45Grabbable g, bool on)
        {
            if (g == null) return;
            foreach (var s in g.GetComponents<F45Shatter>()) if (s != null) s.TestProtected = on;
        }

        IEnumerator GripChoiceChecks(LevelBuilder b, Footlong.InteractionHand right, Footlong.InteractionHand left)
        {
            var gr = F45Grips.Current;
            if (gr == null) yield break;
            var hands = new[] { right, left };
            // where the game measures from: each hand's hover point against its unanimated palm (the desktop rig's
            // controllers are untracked; the headset's hand has them together, F45Grips.TrackHover)
            foreach (var h in hands)
            {
                var pr = h.animator.GetUnanimatedPalmRotation(); var pp = h.animator.GetUnanimatedPalmPosition();
                Log($"grips: {h.xrHand} hand: hover point {h.HoverPosition}, unanimated palm {pp} ({(h.HoverPosition - pp).magnitude * 1000f:0} mm apart; in the palm's frame {Quaternion.Inverse(pr) * (h.HoverPosition - pp)}); " +
                    $"the choice checks use it where it is (put at the palm only if over 25 cm away); side multipliers in use: {string.Join(", ", gr.Settings.Where(kv => kv.Value.SideSource != null).Select(kv => $"{kv.Key} {kv.Value.SideMul:0.###}"))}");
            }

            // ---- the 10-inch plate: 8 grips on each face; each chosen when the hand is in its pose, the disc where the grip says
            var plate = b.Grabbables.FirstOrDefault(x => x != null && x.PropId == "SteelPlate10InchRound" && !x.Broken && x.isActiveAndEnabled && x.GripPoints.Count > 0);
            if (plate == null) Check("the 10-inch plate is held from the face the palm is on (16 grips, both hands)", false, "no intact 10-inch plate with grips");
            else
            {
                var home = plate.RB.position; var homeRot = plate.RB.rotation; bool kin = plate.RB.isKinematic;
                var sb = new System.Text.StringBuilder(); int right16 = 0, total = 0, placedOk = 0, wrongFace = 0;
                foreach (var hand in hands)
                    foreach (var gp in plate.GripPoints.ToList())
                    {
                        var m = new GripMeasure(); Footlong.GrabPoint got = null;
                        yield return StartCoroutine(ChooseAndMeasure(plate, gp, hand, m, x => got = x));
                        total++;
                        bool same = got == gp, back = gp.name.Contains("back"), gotBack = got != null && got.name.Contains("back");
                        if (same) right16++;
                        if (got != null && back != gotBack) wrongFace++;
                        if (m.Within(0.025f, 20f)) placedOk++;
                        if (!same || !m.Within(0.025f, 20f)) sb.Append($"{hand.xrHand} {gp.name} -> {(got != null ? got.name : "none")} ({m.Dist * 1000f:0} mm, {m.Angle:0} deg{(same ? "" : "; " + LastScores)}); ");
                        try { hand.ForceDrop(); } catch (Exception) { }
                        PutBack(plate, home, homeRot, kin);
                    }
                Check("the 10-inch plate is held from the face the palm is on (16 grips, both hands)", total > 0 && right16 == total && wrongFace == 0,
                      $"{plate.GripPoints.Count} grab points; with the plate put so each grip's hold pose is at the palm, the game chose that grip {right16} of {total} times, the other face {wrongFace} times; " +
                      $"held where the grip says (25 mm / 20 deg) {placedOk} of {total}; misses: {(sb.Length == 0 ? "none" : sb.ToString())}");
                // a distance grab keeps today's grips (front face only)
                var mD = new GripMeasure();
                yield return StartCoroutine(GrabAndMeasure(left, TargetOf(plate), true, mD));
                var dgp = left.grabInfo.grabPoint;
                Check("a distance grab of the plate keeps the front-face grips (as before)", dgp != null && !plate.NearOnlyGrips.Contains(dgp) && plate.NearOnlyGrips.All(x => x != null && x.enabled),
                      $"chose {(dgp != null ? dgp.name : "none")}; back-face grips enabled again after the grab: {plate.NearOnlyGrips.All(x => x != null && x.enabled)}");
                try { left.ForceDrop(); } catch (Exception) { }
                PutBack(plate, home, homeRot, kin);
            }

            // ---- the pots (3.3): every grip, rim (8) and side (8), with each hand, as for the plate: the pot put so the grip's
            // hold pose is at the palm, then the game's own grab chooses. 3.2's run reused one pot, which broke in its first
            // grab (the desktop hold target is far off and the pot hit the ground at 60 m/s), so every later grab found
            // nothing. Now each grab takes the next intact pot of the kind in turn (each put back where it lay), and the
            // pot under test takes no collision damage while it is moved into the hand and back.
            foreach (var id in new[] { "ClayPotSmall", "ClayPotLarge" })
            {
                var pots = b.Grabbables.Where(x => x != null && x.PropId == id && !x.Broken && x.isActiveAndEnabled && x.GripPoints.Count > 0 && !x.Interactable.IsBeingHeld).ToList();
                gr.Shapes.TryGetValue(id, out var shape);
                var st = pots.Count > 0 ? pots[0].GripSetting : null;
                string what = $"{id}: each of its 16 grips (rim 8, side 8) chosen when the hand is in its pose (both hands)";
                if (pots.Count == 0 || shape == null || st == null) { Check(what, false, "no intact pot with grips"); continue; }
                Log($"{id}: shape {shape}; side grip {st.SideSummary ?? "none"}");
                if (!pots[0].GripPoints.Any(x => x.name.StartsWith("F45 grip side", StringComparison.Ordinal))) { Check(what, false, "no side grip: " + (st.SideSummary ?? "?")); continue; }
                var homes = pots.ToDictionary(x => x, x => (pos: x.RB.position, rot: x.RB.rotation, kin: x.RB.isKinematic));
                var sb = new System.Text.StringBuilder(); var used = new HashSet<F45Grabbable>();
                int total = 0, same = 0, wrongKind = 0, none = 0, placedOk = 0, broke = 0, next = 0;
                string pens = ""; float penMax = 0f; int penRead = 0;
                foreach (var hand in hands)
                    for (int gi = 0; gi < pots[0].GripPoints.Count; gi++)
                    {
                        // the next intact pot in turn, and its grip of the same name
                        F45Grabbable pot = null;
                        for (int k = 0; k < pots.Count && pot == null; k++) { var c = pots[(next + k) % pots.Count]; if (c != null && !c.Broken && c.GripPoints.Count > gi) { pot = c; next = (next + k + 1) % pots.Count; } }
                        if (pot == null) { sb.Append($"{hand.xrHand} grip {gi}: no intact pot left; "); continue; }
                        used.Add(pot);
                        var gp = pot.GripPoints[gi];
                        bool isSide = gp.name.Contains("side");
                        var m = new GripMeasure(); Footlong.GrabPoint got = null;
                        Protect(pot, true);
                        yield return StartCoroutine(ChooseAndMeasure(pot, gp, hand, m, x => got = x, 0.4f));
                        total++;
                        bool ok = got == gp;
                        if (ok) same++;
                        if (got == null) none++;
                        else if (got.name.Contains("side") != isSide) wrongKind++;
                        if (m.Within(0.025f, 20f)) placedOk++;
                        if (!ok) sb.Append($"{hand.xrHand} {gp.name} -> {(got != null ? got.name : "none")} ({m.Dist * 1000f:0} mm, {m.Angle:0} deg{(m.Error != null ? ", " + m.Error : "")}; {LastScores}); ");
                        // the side grip 0 of each hand: how far the drawn hand goes into the pot's shell, and two pictures
                        if (gp.name == "F45 grip side 0")
                        {
                            var (worst, bone, nv, where) = Penetration(pot, shape, hand, 0f);
                            if (got == gp && nv > 0) { penMax = Mathf.Max(penMax, worst); penRead++; }
                            pens += $"{hand.xrHand} hand on side grip 0 (chose {(got != null ? got.name : "none")}): {nv} glove vertices read, deepest {worst * 1000f:0.0} mm into the shell (nearest bone {bone}, {where}); ";
                            yield return StartCoroutine(GripPictures(b, hand, $"{id}_palm_{hand.xrHand}", new HandRig()));
                        }
                        try { hand.ForceDrop(); } catch (Exception) { }
                        var h = homes[pot];
                        PutBack(pot, h.pos, h.rot, h.kin);
                        yield return new WaitForFixedUpdate();
                        Protect(pot, false);
                        if (pot.Broken) broke++;
                        yield return null;
                    }
                Check(what, total > 0 && same == total && broke == 0,
                      $"{pots[0].GripPoints.Count} grab points; {used.Count} different pot(s) used in turn, protected from collision damage while moved (broken during the test: {broke}); " +
                      $"with the pot put so each grip's hold pose is at the palm, the game chose that grip {same} of {total} times, a grip of the other kind (rim vs side) {wrongKind} times, none {none} times; " +
                      $"held where the grip says (25 mm / 20 deg; the desktop hand reads far off, information only) {placedOk} of {total}; misses: {(sb.Length == 0 ? "none" : sb.ToString())}");
                Check($"{id}: the drawn hand on a side grip stays out of the pot (glove skin at most 3 mm into the wall or rim)", penRead == 2 && penMax <= 0.003f,
                      $"{penRead} of 2 hands held by side grip 0 with glove vertices read (none read fails); deepest {penMax * 1000f:0.0} mm; {pens}");
                Log($"{id}: {pens}(the glove fit at load: {(F45Grips.SkinNotes.TryGetValue(id, out var sn) ? sn : "not run")}; build-time check of the pose's bones: {st.SideSummary})");

                // a palmed pot still breaks when shot, and lets go of the hand. (3.2 dropped it from 3 m: H3VR's collision rule
                // gives an undamaged pot about 640 of its 1000 at the 7 m/s it reaches, so a fresh pot survives that fall,
                // as in H3VR; the shot is the certain break.)
                var dp = pots.FirstOrDefault(x => x != null && !x.Broken);
                var side0 = dp != null ? dp.GripPoints.FirstOrDefault(x => x.name == "F45 grip side 0") : null;
                string whatP = $"{id}: a pot held by a side grip still breaks when shot, and the hand lets go";
                if (dp == null || side0 == null) { Check(whatP, false, "no intact pot left"); continue; }
                var mP = new GripMeasure(); Footlong.GrabPoint gotP = null;
                Protect(dp, true);
                yield return StartCoroutine(ChooseAndMeasure(dp, side0, right, mP, x => gotP = x, 0.4f));
                Protect(dp, false);
                bool heldP = right.IsHoldingSomething && right.HoldingInteractable == dp.Interactable;
                var colP = dp.GetComponentsInChildren<Collider>(false).FirstOrDefault(c => c.GetComponent<F45HitRelay>() != null);
                if (colP != null) Shoot(colP, colP.bounds.center + Vector3.up * 2f + Vector3.forward * 1f, 0.0149f, 253f);
                yield return StartCoroutine(WaitGame(0.3f, 5f));
                bool releasedP = !(right.IsHoldingSomething && right.HoldingInteractable == dp.Interactable);
                Check(whatP, gotP == side0 && heldP && dp.Broken && releasedP,
                      $"held by {(gotP != null ? gotP.name : "none")}: {heldP}; a .45 ball through the hit relay: broken {dp.Broken}; hand released {releasedP}");
                try { if (right.IsHoldingSomething) right.ForceDrop(); } catch (Exception) { }
            }
        }
    }
}
