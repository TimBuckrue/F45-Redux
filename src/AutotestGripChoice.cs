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

        /// <summary>the game's own grab with the prop placed for `gp`: which grab point it chose, and how well it is held</summary>
        IEnumerator ChooseAndMeasure(F45Grabbable g, Footlong.GrabPoint gp, Footlong.InteractionHand hand, GripMeasure m, Action<Footlong.GrabPoint> chosen, float settle = 0.4f)
        {
            try { if (hand.IsHoldingSomething) hand.ForceDrop(); } catch (Exception) { }
            Footlong.GrabPoint got = null;
            try
            {
                hand.doNotDrop.Set(6f);
                PlaceForGrip(g, gp, hand);
                hand.ForceGrab(g.Interactable, null, Footlong.InteractionHand.GrabInput.Grip);
                got = hand.grabInfo.grabPoint;
            }
            catch (Exception e) { m.Error = e.GetType().Name + ": " + e.Message; }
            chosen(got);
            float g0 = Time.time, r0 = Time.realtimeSinceStartup;
            while (Time.time - g0 < settle && Time.realtimeSinceStartup - r0 < 5f) { yield return new WaitForFixedUpdate(); yield return null; }
            if (m.Error == null) Measure(hand, TargetOf(g), m);
        }

        /// <summary>how far the hand's rendered bones (as spheres of `t` meters) reach into a pot's shell (its wall and base,
        /// from the measured profile; 3.3: the inside of the pot is free space, as the thumb over the rim needs)</summary>
        static (float worst, string bone) Penetration(F45Grabbable pot, PropShape s, Footlong.InteractionHand hand, float t)
        {
            float worst = 0f; string which = "none";
            var bones = HandRenderers(hand).OfType<SkinnedMeshRenderer>().SelectMany(r => r.bones ?? new Transform[0]).Where(x => x != null).Distinct().ToList();
            float S = Mathf.Abs(pot.transform.lossyScale.x) > 1e-4f ? pot.transform.lossyScale.x : 1f;
            foreach (var bt in bones)
            {
                var p = pot.transform.InverseTransformPoint(bt.position) * S;      // the pot's frame in meters, as the shape
                float depth = F45Grips.ShellDepth(s, p);
                if (depth <= 0f)
                {
                    // outside the shell: within t of its surface still touches (sphere of radius t)
                    float near = 0f;
                    foreach (var dir in new[] { Vector3.up, Vector3.down, Vector3.left, Vector3.right, Vector3.forward, Vector3.back })
                        near = Mathf.Max(near, F45Grips.ShellDepth(s, p + dir * t));
                    if (near <= 0f) continue;
                    depth = near - t;
                }
                float pen = depth + t;
                if (pen > worst) { worst = pen; which = bt.name; }
            }
            return (worst, which);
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
                        if (!same || !m.Within(0.025f, 20f)) sb.Append($"{hand.xrHand} {gp.name} -> {(got != null ? got.name : "none")} ({m.Dist * 1000f:0} mm, {m.Angle:0} deg); ");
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
                string pens = "";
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
                        if (!ok) sb.Append($"{hand.xrHand} {gp.name} -> {(got != null ? got.name : "none")} ({m.Dist * 1000f:0} mm, {m.Angle:0} deg{(m.Error != null ? ", " + m.Error : "")}); ");
                        // the side grip 0 of each hand: how far the drawn hand goes into the pot's shell, and two pictures
                        if (gp.name == "F45 grip side 0")
                        {
                            var (worst, bone) = Penetration(pot, shape, hand, 0.009f);
                            pens += $"{hand.xrHand} hand on side grip 0 (chose {(got != null ? got.name : "none")}): deepest drawn bone (9 mm thick) {worst * 1000f:0} mm into the shell ({bone}); ";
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
                Log($"{id}: {pens}(build-time check of the pose on the pot: {st.SideSummary})");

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
