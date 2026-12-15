// Friendly 45 Range: H3VR's breakable props, re-running H3VR's own rules with the data the extractor read from the
// player's H3VR install (cache "breakables"):
//   F45Shatter   FistVR.UberShatterable: integrity, per-class damage multipliers and cut-offs (projectile, melee,
//                explosive, collision), the collision rule, Shatter (Core off, collider off, shards on with H3VR's
//                forces, effects spawned at their points, the shatter sound after the speed-of-sound delay), and the
//                explosive pass-through to the shards (next frame)
//   F45SodaCan   FistVR.SodaCan: crumple + spray, rupture, explode (yellow mist, can gone) by kinetic damage
//   F45Damage    FistVR.Damage, filled from H3VR2's hits (see F45HitRelay / DamageMapping)
using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace Friendly45Range
{
    public enum F45DamageClass { Abstract, Projectile, Explosive, Melee, Environment }

    public class F45Damage
    {
        public F45DamageClass Class;
        public float Blunt, Piercing, Cutting, TotalKinetic;
        public Vector3 Point, HitNormal, StrikeDir;
        public F45Damage Copy() => (F45Damage)MemberwiseClone();
        public override string ToString() => $"{Class} blunt {Blunt:F0} piercing {Piercing:F0} cutting {Cutting:F0} kinetic {TotalKinetic:F0}";
    }

    /// <summary>One H3VR UberShatterable (several may share a body: the standee's parts)</summary>
    public class F45Shatter : MonoBehaviour
    {
        public ShatterInfo Info;
        public float Integrity, StartIntegrity;
        public bool Shattered;
        public Rigidbody RB;                                 // the body's rigidbody when H3VR's RB field is this body
        public readonly List<GameObject> Core = new List<GameObject>();
        public readonly List<Collider> C = new List<Collider>();
        public readonly List<GameObject> Shards = new List<GameObject>();
        public readonly List<F45Shatter> PassThrough = new List<F45Shatter>();
        public readonly List<Transform> SpawnPoints = new List<Transform>();
        public Transform Self;                               // the object at Info.node (spawn point fallback)
        public F45Grabbable Grab;
        public Action<F45Shatter> OnShattered;
        F45Damage pending;
        internal static int Count;
        internal static readonly List<string> Log = new List<string>();

        public void Init()
        {
            Integrity = UnityEngine.Random.Range(Info.integrity[0], Info.integrity[1]);
            StartIntegrity = Integrity;
        }

        static float V(float[] a, int i) => a != null && a.Length > i ? a[i] : 1f;

        /// <summary>FistVR.UberShatterable.Damage</summary>
        public void Damage(F45Damage d)
        {
            bool broke = false;
            float b = d.Blunt, p = d.Piercing, c = d.Cutting;
            if (d.Class == F45DamageClass.Melee) { b *= V(Info.melee, 0); p *= V(Info.melee, 1); c *= V(Info.melee, 2); }
            float n = b + p + c;
            int k = d.Class == F45DamageClass.Projectile ? 0 : d.Class == F45DamageClass.Melee ? 1 : d.Class == F45DamageClass.Explosive ? 2 : -1;
            if (k >= 0)
            {
                n = Mathf.Clamp(n - V(Info.cutoffs, k), 0f, n);
                if (n <= 0f) return;
                n *= V(Info.mults, k);
                Integrity -= n;
                float rel = n / StartIntegrity;
                if (Integrity <= 0f) { Shatter(d.Point, d.StrikeDir, k == 2 ? rel : rel * 0.4f); broke = true; }
            }
            else
            {
                n = d.TotalKinetic;
                Integrity -= n;
                if (Integrity <= 0f) { Shatter(d.Point, d.StrikeDir, n / StartIntegrity); broke = true; }
            }
            if (PassThrough.Count > 0 && d.Class == F45DamageClass.Explosive) pending = d.Copy();
            else if (PassThrough.Count > 0 && broke && d.Class == F45DamageClass.Melee) pending = d.Copy();
            // a shattered object is switched off (its Core is all there was): the builder runs the pass-through for it
            if (pending != null && Shattered && !isActiveAndEnabled && LevelBuilder.Current != null)
            {
                var p0 = pending; pending = null;
                LevelBuilder.Current.StartCoroutine(PassOn(p0));
            }
        }

        void Update()
        {
            // H3VR passes an explosion on to the shards one frame later (PassThroughDamage), once they are active
            if (pending != null && Shattered)
            {
                var d = pending; pending = null;
                StartCoroutine(PassOn(d));
            }
        }

        IEnumerator PassOn(F45Damage d)
        {
            yield return null;
            foreach (var s in PassThrough)
            {
                if (s == null) continue;
                if (d.Class == F45DamageClass.Explosive) s.Damage(d.Copy());
                else if (Vector3.Distance(d.Point, s.transform.position) < UnityEngine.Random.Range(V(Info.meleePassRange, 0), V(Info.meleePassRange, 1)))
                    s.Shatter(d.Point, d.StrikeDir, UnityEngine.Random.Range(0.1f, 0.8f));
            }
        }

        /// <summary>FistVR.UberShatterable.OnCollisionEnter</summary>
        public void Collided(Collision col)
        {
            if (Shattered || TestProtected) return;
            float v = Mathf.Clamp(col.relativeVelocity.magnitude, 0f, 10f);
            float m = 5f;
            if (col.rigidbody != null) m = Mathf.Clamp(col.rigidbody.mass, 0.1f, 10f);
            float n = v * m;
            n = Mathf.Clamp(n - V(Info.cutoffs, 3), 0f, n);
            if (n <= 0f) return;
            n *= V(Info.mults, 3);
            float rel = n / StartIntegrity;
            Integrity -= n;
            LastCollision = $"with {(col.collider != null ? col.collider.name : "?")}{(col.rigidbody != null && col.rigidbody.isKinematic ? " (kinematic)" : "")}: relative speed {col.relativeVelocity.magnitude:F2} m/s, other mass {m:F2} -> {n:F0} of {StartIntegrity:F0} (integrity left {Integrity:F0})";
            if (Integrity <= 0f)
            {
                var pt = col.contactCount > 0 ? col.GetContact(0).point : transform.position;
                Shatter(pt, col.relativeVelocity.normalized, rel * 0.3f);
            }
        }

        internal string LastCollision;
        /// <summary>self-test only (3.3): collisions do no damage while the test moves the prop into a hand and back (the
        /// desktop rig's hold target can be far off, and 3.2's run broke the pot on the ground at 60 m/s)</summary>
#pragma warning disable CS0649   // set only by the self-test, which the release build leaves out
        internal bool TestProtected;
#pragma warning restore CS0649

        /// <summary>FistVR.UberShatterable.Shatter</summary>
        public void Shatter(Vector3 point, Vector3 dir, float intensity)
        {
            if (Shattered) return;
            Shattered = true;
            Count++;
            if (Grab != null && Info.hasObject) Grab.Break();        // O: released from the hand, pickup-locked
            var fx = Plugin.Scene.breakables.fx;
            for (int i = 0; i < Info.spawn.Count; i++)
            {
                var s = Info.spawn[i];
                var at = i < SpawnPoints.Count && SpawnPoints[i] != null ? SpawnPoints[i] : (Self != null ? Self : transform);
                var rot = s.rot == 1 ? Quaternion.LookRotation(dir.sqrMagnitude > 1e-8f ? dir : Vector3.forward) : s.rot == 2 ? Quaternion.identity : at.rotation;
                F45Fx.Spawn(s.fx, at.position, rot);
            }
            var head = Footlong.Singleton<Footlong.Player>.I != null && Footlong.Singleton<Footlong.Player>.I.Head != null ? Footlong.Singleton<Footlong.Player>.I.Head.position : transform.position;
            var pos = Self != null ? Self.position : transform.position;
            float delay = Vector3.Distance(pos, head) / 343f + UnityEngine.Random.Range(0.07f, 0.11f);
            F45Sfx.Play(Info.audio, pos, delay);
            float num = Mathf.Lerp(0.5f, 15f, intensity);
            bool hasRb = RB != null;
            Vector3 v0 = hasRb ? RB.linearVelocity : Vector3.zero, w0 = hasRb ? RB.angularVelocity : Vector3.zero;
            if (Core.Count > 0)
            {
                foreach (var g in Core) if (g != null) g.SetActive(false);
            }
            else if (hasRb) RB.isKinematic = false;
            if (Info.colliderDisable) foreach (var c in C) if (c != null) c.enabled = false;
            var center = Self != null ? Self.position : transform.position;
            foreach (var s in Shards)
            {
                if (s == null) continue;
                s.transform.SetParent(LevelBuilder.Current != null ? LevelBuilder.Current.BodyRoot : null, true);
                s.SetActive(true);
                var srb = s.GetComponent<Rigidbody>();
                if (srb == null) continue;
                Vector3 vec = (s.transform.position - center).normalized + dir.normalized * 0.5f;
                if (hasRb) { srb.linearVelocity = v0; srb.angularVelocity = w0; }
                if (Info.applyForce) srb.AddExplosionForce(num * UnityEngine.Random.Range(0.1f, 0.5f), point, 1f, 0.1f, ForceMode.VelocityChange);
                if (Info.applyDirectional) srb.AddForceAtPosition(dir * num, point, ForceMode.VelocityChange);
                if (Info.applyNoised)
                {
                    srb.AddForceAtPosition(UnityEngine.Random.onUnitSphere * V(Info.noise, 0), point, ForceMode.VelocityChange);
                    srb.AddTorque(UnityEngine.Random.onUnitSphere * V(Info.noise, 1), ForceMode.VelocityChange);
                }
            }
            if (Core.Count > 0 && hasRb && Info.ownsBody)
            {
                // H3VR destroys the rigidbody; nothing of the body is left once its Core is off: switch it off
                RB.isKinematic = true;
                RB.detectCollisions = false;
                gameObject.SetActive(false);
            }
            Log.Add($"{name} {Info.node}: shattered ({intensity:F2}), {Shards.Count} shards, {Info.spawn.Count} effects");
            OnShattered?.Invoke(this);
        }
    }

    /// <summary>FistVR.SodaCan</summary>
    public class F45SodaCan : MonoBehaviour
    {
        public SodaInfo Info;
        public Rigidbody RB;
        public readonly Dictionary<string, GameObject> Display = new Dictionary<string, GameObject>();
        public F45Grabbable Grab;
        GameObject current;
        bool sploded, ruptured, spraying;
        float pressure = 1f;
        readonly List<ParticleSystem> sprays = new List<ParticleSystem>();
        readonly List<AudioSource> sprayAudio = new List<AudioSource>();
        internal static int Exploded, Ruptured, Crumpled;
        internal string LastEvent;
        internal int Hits, BlastHits;

        public void Setup()
        {
            Display.TryGetValue("Can_Undamaged", out current);
        }

        public void Damage(F45Damage d)
        {
            Hits++;
            if (d.Class == F45DamageClass.Explosive) BlastHits++;
            LastEvent = $"hit {Hits}: {d} (no change)";
            if (!sploded && !ruptured && d.TotalKinetic > 400f) { sploded = true; Explode(); }
            else if (!sploded && !ruptured && d.TotalKinetic > UnityEngine.Random.Range(200f, 400f) && pressure > 0.5f) { ruptured = true; Rupture(d.HitNormal, d.Point, d.StrikeDir); }
            else if (!sploded && !ruptured && d.TotalKinetic >= 0.5f && d.Class == F45DamageClass.Projectile && pressure > 0.1f)
            {
                SetDisplay("Can_Crumpled");
                CreateSpewer(-d.StrikeDir, d.Point);
                Crumpled++;
                LastEvent = "crumpled and spraying";
            }
            if (RB != null) RB.AddForceAtPosition(d.StrikeDir * d.TotalKinetic * 0.01f, d.Point, ForceMode.Impulse);
        }

        void Explode()
        {
            if (pressure > 0f)
            {
                if (RB != null) RB.AddForceAtPosition(Vector3.up * pressure * Info.maxSodaForce, transform.position, ForceMode.Impulse);
                F45Fx.Spawn(Info.explosion, transform.position, UnityEngine.Random.rotation);
            }
            pressure = 0f;
            Exploded++;
            LastEvent = "exploded";
            if (Grab != null) Grab.Break();
            Destroy(gameObject);
        }

        void Rupture(Vector3 hitNormal, Vector3 hitPoint, Vector3 force)
        {
            TurnSpewersOff();
            if (pressure > 0f)
            {
                if (RB != null) RB.AddForceAtPosition(force.normalized * pressure * Info.maxSodaForce, hitPoint, ForceMode.Impulse);
                F45Fx.Spawn(Info.rupture, hitPoint, Quaternion.LookRotation(-hitNormal, UnityEngine.Random.onUnitSphere));
            }
            pressure = 0f;
            Ruptured++;
            var up = transform.up;
            if (Vector3.Dot(hitNormal.normalized, up) > 0.5f) { SetDisplay("Can_RupturedBottom"); LastEvent = "ruptured (bottom)"; return; }
            if (Vector3.Dot(hitNormal.normalized, -up) > 0.5f) { SetDisplay("Can_RupturedTop"); LastEvent = "ruptured (top)"; return; }
            var rel = (hitPoint - transform.position).normalized;
            if (Vector3.Dot(rel, up) > 0.3f) { SetDisplay("Can_RupturedSideTop"); LastEvent = "ruptured (side, top)"; return; }
            if (Vector3.Dot(rel, -up) > 0.3f) { SetDisplay("Can_RupturedSideBottom"); LastEvent = "ruptured (side, bottom)"; return; }
            if (Vector3.Dot(-hitNormal, force) > 0.5f) { SetDisplay("Can_RupturedSideCenter"); LastEvent = "ruptured (side, center)"; }
            else { SetDisplay("Can_RupturedSideGlance"); LastEvent = "ruptured (side, glancing)"; }
        }

        void CreateSpewer(Vector3 facing, Vector3 pos)
        {
            var go = F45Fx.Spawn(Info.spray, pos, Quaternion.LookRotation(facing.sqrMagnitude > 1e-8f ? facing : Vector3.up, UnityEngine.Random.onUnitSphere), transform);
            if (go == null) return;
            var ps = go.GetComponentInChildren<ParticleSystem>();
            if (ps != null) sprays.Add(ps);
            var a = go.GetComponent<AudioSource>();
            if (a != null) { sprayAudio.Add(a); a.Play(); }
            spraying = true;
        }

        void TurnSpewersOff()
        {
            spraying = false;
            foreach (var s in sprays) if (s != null) { var e = s.emission; e.rateOverTime = 0f; }
            foreach (var a in sprayAudio) if (a != null) a.Stop();
        }

        void SetDisplay(string key)
        {
            if (!Display.TryGetValue(key, out var go) || go == null) return;
            if (current != null) current.SetActive(false);
            current = go;
            current.SetActive(true);
        }

        void FixedUpdate()
        {
            if (RB == null) return;
            if (spraying)
            {
                RB.mass = Mathf.Lerp(0.05f, 0.4f, pressure * pressure);
                pressure -= Time.deltaTime * 0.1f * sprays.Count;
                if (pressure <= 0f) { spraying = false; TurnSpewersOff(); }
            }
            if (sprays.Count > 0 && spraying)
                for (int i = 0; i < sprays.Count; i++)
                {
                    if (sprays[i] == null) continue;
                    var e = sprays[i].emission; e.rateOverTime = 15f * pressure;
                    if (i < sprayAudio.Count && sprayAudio[i] != null) sprayAudio[i].volume = pressure;
                    RB.AddForceAtPosition(pressure * Info.maxSprayForce * sprays[i].transform.forward, sprays[i].transform.position);
                }
        }
    }

    /// <summary>FistVR.ReactiveSteelTarget: a bullet (projectile class only) rings the steel with H3VR's clip, volume
    /// scaled by the hit's kinetic energy (x 0.0025, 0.05..1), at most every HitSoundRefire seconds, delayed by the
    /// distance to the player's head / 343 + 0.04 s, through H3VR's pooled source (GenericLongRange for all of them)</summary>
    public class F45Steel : MonoBehaviour
    {
        public SteelInfo Info;
        float refireTick;
        internal static int Rings;
        internal static string Last;
        internal float LastDelay, LastVolume, LastDistance;
        internal string LastClip;

        void Update() { if (refireTick > 0f) refireTick -= Time.deltaTime; }

        public void Damage(F45Damage d)
        {
            if (d.Class != F45DamageClass.Projectile) return;
            PlayHitSound(Mathf.Clamp(d.TotalKinetic * 0.0025f, 0.05f, 1f));
        }

        void PlayHitSound(float mult)
        {
            if (refireTick > 0f) return;
            refireTick = Info.refire;
            var a = Info.audio;
            if (a?.clips == null || a.clips.Length == 0 || F45Sfx.Clips == null) return;
            int id = a.clips[UnityEngine.Random.Range(0, a.clips.Length)];
            if (id < 0 || id >= F45Sfx.Clips.Length || F45Sfx.Clips[id] == null) return;
            var head = Footlong.Singleton<Footlong.Player>.I != null && Footlong.Singleton<Footlong.Player>.I.Head != null ? Footlong.Singleton<Footlong.Player>.I.Head.position : transform.position;
            float dist = Vector3.Distance(transform.position, head);
            float delay = dist / 343f + 0.04f;
            float vol = UnityEngine.Random.Range(a.volume[0] * mult, a.volume[1] * mult);
            float pitch = UnityEngine.Random.Range(a.pitch[0], a.pitch[1]);
            F45Sfx.PlayPooled(Info.pool ?? "GenericLongRange", F45Sfx.Clips[id], transform.position, vol, pitch, delay);
            Rings++;
            LastDelay = delay; LastVolume = vol; LastDistance = dist; LastClip = Plugin.Scene.breakables.sfx[id].name;
            Last = $"{name}: {LastClip} volume {vol:F2} pitch {pitch:F2} after {delay:F3} s ({dist:F1} m)";
        }
    }

    /// <summary>Routes collisions of a body's colliders to the H3VR script that would receive them</summary>
    public class F45CollisionRouter : MonoBehaviour
    {
        public readonly Dictionary<Collider, F45Shatter> ByCollider = new Dictionary<Collider, F45Shatter>();

        void OnCollisionEnter(Collision col)
        {
            int n = col.contactCount;
            for (int i = 0; i < n; i++)
            {
                var c = col.GetContact(i).thisCollider;
                if (c != null && ByCollider.TryGetValue(c, out var s) && s != null && s.isActiveAndEnabled) { s.Collided(col); return; }
            }
        }
    }

    /// <summary>H3VR's shatter sounds: a random clip of the event, volume and pitch from its ranges, 3D at the point</summary>
    internal static class F45Sfx
    {
        internal static AudioClip[] Clips;
        internal static int Played;
        internal static string Last;

        internal static void Load(BreakablesData b, Dictionary<string, byte[]> files, Func<UnityEngine.Object, UnityEngine.Object> track)
        {
            Clips = new AudioClip[b?.sfx?.Count ?? 0];
            if (b?.sfx == null) return;
            foreach (var s in b.sfx)
                if (s.id >= 0 && s.id < Clips.Length && files.TryGetValue(s.file, out var wav))
                    Clips[s.id] = (AudioClip)track(Wav.ToClip(wav, "F45 " + s.name));
        }

        internal static void Play(AudioEventInfo a, Vector3 pos, float delay)
        {
            if (a?.clips == null || a.clips.Length == 0 || Clips == null) return;
            int id = a.clips[UnityEngine.Random.Range(0, a.clips.Length)];
            if (id < 0 || id >= Clips.Length || Clips[id] == null) return;
            float vol = UnityEngine.Random.Range(a.volume[0], a.volume[1]);
            float pitch = UnityEngine.Random.Range(a.pitch[0], a.pitch[1]);
            // UberShatterable: SM.PlayCoreSoundDelayed(FVRPooledAudioType.Generic, ...)
            PlayPooled("Generic", Clips[id], pos, vol, pitch, delay);
        }

        /// <summary>as H3VR's SM plays through its pooled sources: the pool's AudioSource settings (resources.assets
        /// PooledSource_&lt;type&gt;: distances, custom rolloff curve, spread, doppler), the event's volume and pitch</summary>
        internal static AudioSource PlayPooled(string pool, AudioClip clip, Vector3 pos, float vol, float pitch, float delay)
        {
            AudioSettings ps = null;
            Plugin.Scene?.breakables?.pools?.TryGetValue(pool, out ps);
            var src = PlayClip(clip, pos, vol, pitch, delay, ps);
            LastPool = pool;
            return src;
        }

        internal static string LastPool;

        /// <summary>Unity's attenuation for these settings at a distance (what the listener hears, 0..1, before volume)</summary>
        internal static float Attenuation(AudioSettings s, float dist)
        {
            if (s == null) return 1f;
            if (s.rolloff == 2 && s.curve != null) return Mathf.Clamp01(Curve(s.curve).Evaluate(dist / Mathf.Max(0.01f, s.maxDistance)));
            if (s.rolloff == 1) return Mathf.Clamp01(1f - (dist - s.minDistance) / Mathf.Max(0.01f, s.maxDistance - s.minDistance));
            return Mathf.Clamp01(s.minDistance / Mathf.Max(s.minDistance, dist));
        }

        internal static AnimationCurve Curve(float[][] keys)
        {
            var ac = new AnimationCurve();
            foreach (var k in keys) if (k != null && k.Length >= 4) ac.AddKey(new Keyframe(k[0], k[1], k[2], k[3]));
            return ac;
        }

        internal static void Apply(AudioSource src, AudioSettings s)
        {
            if (s == null)
            {
                src.minDistance = 1f; src.maxDistance = 500f; src.rolloffMode = AudioRolloffMode.Logarithmic; src.dopplerLevel = 0f;
                return;
            }
            src.minDistance = s.minDistance;
            src.maxDistance = s.maxDistance;
            src.spatialBlend = s.spatial;
            src.spread = s.spread * 360f;
            src.dopplerLevel = s.doppler;
            src.priority = s.priority;
            if (s.rolloff == 2 && s.curve != null && s.curve.Length > 0)
            {
                src.rolloffMode = AudioRolloffMode.Custom;
                src.SetCustomCurve(AudioSourceCurveType.CustomRolloff, Curve(s.curve));
            }
            else src.rolloffMode = s.rolloff == 1 ? AudioRolloffMode.Linear : AudioRolloffMode.Logarithmic;
        }

        internal static AudioSource PlayClip(AudioClip clip, Vector3 pos, float vol, float pitch, float delay, AudioSettings settings, Transform parent = null, bool loop = false)
        {
            var go = new GameObject("F45 sound " + clip.name);
            if (parent != null) go.transform.SetParent(parent, false);
            go.transform.position = pos;
            var src = go.AddComponent<AudioSource>();
            src.clip = clip;
            src.volume = vol * Plugin.CfgEffectsVolume.Value;
            src.pitch = pitch;
            src.spatialBlend = 1f;
            Apply(src, settings);
            src.loop = loop;
            if (delay > 0f) src.PlayDelayed(delay); else src.Play();
            if (!loop) UnityEngine.Object.Destroy(go, delay + clip.length / Mathf.Max(0.05f, Mathf.Abs(pitch)) + 0.5f);
            Played++;
            Last = $"{clip.name} at {pos} volume {vol:F2} pitch {pitch:F2} delay {delay:F2} s";
            return src;
        }
    }
}
