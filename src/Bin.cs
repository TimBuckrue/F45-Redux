// Friendly 45 Range: H3VR's Destructobin (the trash bin beside the player) and the explosion tracker.
//   F45Bin   FistVR.Destructobin on H3VR's DestructionTrigger box: OnTriggerStay, for a collider whose attached
//            rigidbody is a physical object (H3VR: FVRPhysicalObject; here: a game item, i.e. a SerializableObjectRoot,
//            or one of this level's grabbable props), unless it is the bin itself, sits in a quickbelt slot (here:
//            stored or worn: Storable.IsInStorage), or is a Sosig part: released from the hand if held, then destroyed.
//            H3VR plays no sound and spawns no effect. H3VR2 removes items the way its own ItemDestroyerGate and the
//            Vendo's RecyclR do: UnityEngine.Object.Destroy on the item root (and on every body of a compound).
//   Explosions  FragExplosion.Explode (Harmony prefix) is noted, so the fragments it fires reach H3VR's rules as
//            explosive damage (H3VR2's hits carry no damage class).
using System;
using System.Collections.Generic;
using Footlong;
using Footlong.Serialization;
using UnityEngine;

namespace Friendly45Range
{
    public class F45Bin : MonoBehaviour
    {
        public Rigidbody Own;
        internal static int Destroyed;
        internal static readonly List<string> Log = new List<string>();
        // objects already handed to Destroy (it takes effect at the end of the frame; OnTriggerStay comes once per
        // collider of the object and per physics step until then): each object is handled once
        static readonly HashSet<int> gone = new HashSet<int>();
        internal static void Reset() { gone.Clear(); Log.Clear(); Destroyed = 0; }

        void OnTriggerStay(Collider other)
        {
            var rb = other != null ? other.attachedRigidbody : null;
            if (rb == null || rb == Own) return;
            var go = rb.gameObject;
            if (gone.Contains(go.GetInstanceID())) return;
            if (go.GetComponent<Footlong.AI.SosigLink>() != null) return;
            bool item = go.GetComponent<SerializableObjectRoot>() != null;
            bool prop = go.GetComponent<F45Grabbable>() != null;
            var crb = go.GetComponent<CompoundRigidbody>();
            if (!item && !prop && crb == null) return;
            if (go.TryGetComponent<Storable>(out var st) && st.IsInStorage) return;      // H3VR: QuickbeltSlot != null
            // H3VR: if held, the hand lets go first (ForceSetInteractable(null) + EndInteraction)
            var inter = go.GetComponent<Interactable>();
            if (inter == null && crb != null) inter = crb.GetComponent<Interactable>();
            try { if (inter != null && inter.IsBeingHeld) { var t = go.GetComponent<Throwable>(); if (t != null) t.doNotThrowWhenDropped = true; inter.ForceDrop(); } }
            catch (Exception) { }
            string name = go.name;
            gone.Add(go.GetInstanceID());
            if (crb != null)
            {
                foreach (var c in crb.childBodies) if (c != null) { gone.Add(c.gameObject.GetInstanceID()); Destroy(c.gameObject); }
                gone.Add(crb.gameObject.GetInstanceID());
                Destroy(crb.gameObject);
            }
            else Destroy(go);
            Destroyed++;
            Log.Add(name + (item ? " (item)" : prop ? " (prop)" : " (compound)"));
            Plugin.Log.LogInfo("[Friendly45] trash bin: destroyed " + name);
        }
    }

    internal static class Explosions
    {
        static readonly List<(Vector3 pos, float time)> recent = new List<(Vector3, float)>();
        internal static int Noted;

        internal static void Note(Vector3 pos)
        {
            recent.Add((pos, Time.realtimeSinceStartup));
            Noted++;
            if (recent.Count > 16) recent.RemoveAt(0);
            try { Blast(pos); } catch (Exception e) { Plugin.Log.LogWarning("[Friendly45] blast: " + e.Message); }
        }

        internal static int BlastHits;
        internal static string LastBlast;

        /// <summary>H3VR's Explosion radius damage (FistVR.Explosion.Explode, DoesRadiusDamage): every collider within
        /// ExplosionRadius gets PointsDamageMax x DamageCurve(distance from the blast to the collider's transform) x 0.5
        /// (H3VR's factor outdoors; 1-1.5 only in its indoor sound environments) as class Explosive, 90 % blunt and 10 %
        /// piercing, one damage per collider. H3VR's line-of-sight test (x 0.01 behind its blocker layer) is not
        /// rebuilt: nothing in this level is on that layer. The fragments the game's FragExplosion fires stand in for
        /// H3VR's shrapnel (its explosion also fires 120 BallisticProjectiles at 150-400 m/s) and stay projectiles.</summary>
        internal static void Blast(Vector3 pos)
        {
            var bl = Plugin.Scene?.breakables?.blast;
            if (bl == null || LevelBuilder.Current == null || bl.curve == null) return;
            var curve = F45Sfx.Curve(bl.curve);
            int n = 0;
            foreach (var c in Physics.OverlapSphere(pos, bl.radius, ~0, QueryTriggerInteraction.Ignore))
            {
                var relay = c != null ? c.GetComponent<F45HitRelay>() : null;
                if (relay == null) continue;
                var v = c.transform.position - pos;
                float p = bl.max * curve.Evaluate(v.magnitude) * bl.outdoorFactor;
                if (p <= 0f) continue;
                relay.Apply(new F45Damage { Class = F45DamageClass.Explosive, Blunt = p * 0.9f, Piercing = p * 0.1f, TotalKinetic = p,
                                            Point = c.transform.position, HitNormal = -v, StrikeDir = v.sqrMagnitude > 1e-8f ? v.normalized : Vector3.up });
                n++;
            }
            BlastHits += n;
            LastBlast = $"blast at {pos}: {n} colliders of the level's props within {bl.radius} m";
        }

        /// <summary>a hit within FragExplosion's virtual-fragment radius (10 m) of an explosion of the last 0.5 s</summary>
        internal static bool IsFragment(Vector3 point)
        {
            float now = Time.realtimeSinceStartup;
            for (int i = recent.Count - 1; i >= 0; i--)
                if (now - recent[i].time < 0.5f && (recent[i].pos - point).sqrMagnitude < 12f * 12f) return true;
            return false;
        }
    }

    public partial class LevelBuilder
    {
        internal readonly List<F45Bin> Bins = new List<F45Bin>();

        void BuildBin(SceneData data)
        {
            Bins.Clear();
            F45Bin.Reset();
            foreach (var bi in data.breakables?.bins ?? new List<BinInfo>())
            {
                if (!bodyTransforms.TryGetValue(bi.body, out var t) || !bi.enabled) continue;
                var go = new GameObject("F45 " + bi.node);
                go.layer = 0;
                go.transform.SetParent(t, false);
                go.transform.localPosition = Env.V3(bi.pos);
                go.transform.localRotation = Env.Q(bi.rot);
                go.transform.localScale = Env.V3(bi.scale);
                var box = go.AddComponent<BoxCollider>();
                box.isTrigger = true;
                box.center = Env.V3(bi.center);
                box.size = Env.V3(bi.size);
                var bin = go.AddComponent<F45Bin>();
                bin.Own = bodies.TryGetValue(bi.body, out var rb) ? rb : null;
                Bins.Add(bin);
            }
            Stats.BinVolumes = Bins.Count;
        }
    }
}
