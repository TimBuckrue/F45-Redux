// F45-Redux 4.3: H3VR's six flashlight attachments (FistVR.LaserLightAttachment flashlights on H3VR's Picatinny mount),
// rebuilt from the cache (lights/, extractor 2.11) as H3VR2 attachments made of the game's own components.
//
//   Body      The meshes, materials, and physics boxes of H3VR's prefab, in its root's space. The light's LightParts
//             object (H3VR's spot light and its volumetric cone) is switched with the light, as in H3VR. H3VR's lens glow
//             sphere is left out: without H3VR's bloom it is a solid white ball.
//   Attaching The game's own VirtualRigidbody, Interactable, Throwable, and Attachment, set up as the game's own lasers are
//             (type LaserLight, one Rail attach point compatible with the game's 1913 rail), so it hovers, snaps, slides,
//             and detaches on every Picatinny rail of the game by the game's own rules (Attachment.Update / TryFit). H3VR's
//             lights sit on the rail with their origin and point up out of it, as the game's optics do, so the attach
//             point is the origin. Its rail footprint is the body's length. H3VR's attach and detach sounds play, and the
//             game's own index click of its laser as the light steps along a rail.
//   Holding   One grab point with the hand pose of the game's own rail laser (Laser_Nstar's _MainGrip, both hands),
//             placed on the light as that grab point sits on the laser. A mounted light can be grabbed directly, as H3VR
//             lets the hand take a mounted light's interface (IAttachmentModifier.AllowDirectGrab); the game's own
//             laser grab works too. Without the laser's prefab the light is held where the hand takes it.
//   Switching While a hand holds the light, mounted or not (the owner's rule, as the game's own lasers; H3VR switches
//             only a mounted light), a tap of the upper face button (B/Y, H3VR2's Secondary) shorter than 0.6 s switches
//             between Off and the saved setting (On Low at first), by H3VR's LaserLightAttachment rule, with LaserLightUI's
//             click (on) or clack (off). Holding it 0.6 s opens H3VR's settings panel there, which is not rebuilt. A
//             light keeps its state when attached, detached, dropped, or holstered.
//   The light URP's own spot with H3VR's color, intensity, range, and angle. URP's cookies and additional-light
//             shadows are off in the game's pipeline asset: the inner angle is fitted to H3VR's cookie instead, and the
//             light casts no shadows.
//   Storing   A Storable with the game laser's storage definition (src/LightStorage.cs): pockets, quick belt slots, and
//             storage grids take it as they take Laser_Nstar. Its beam is dark while it is stored, as the laser's.
//   Saving    No SerializableObjectRoot: vault saves skip it, and a gun saved with one attached loads without it, with
//             or without the mod (AttachmentMount saves the index -1, which restores nothing). A pocket, a slot, or a grid
//             cell holding one saves as empty, so it is gone after a reload, as a loose one is.
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Footlong;
using Footlong.Content;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace F45Redux
{
    // ---------------------------------------------------------------------------------------------- cache model
    public class LightsDoc
    {
        public int format;
        public string pool;
        public LightToggleSounds toggle;
        public List<LightDef> lights;
        public List<TexInfo> textures;
        public List<MatInfo> materials;
        public List<MeshInfo> meshes;
        public List<SfxInfo> sfx;
    }

    public class LightToggleSounds { public AudioEventInfo click, clack; }

    public class LightDef
    {
        public string prefab, id, name, spawnerId, mount, partsNode;
        public bool biDirectional;
        public float mass, drag, angularDrag;
        public List<LightRend> renderers;
        public List<LightCol> colliders;
        public LightBox sensor;
        public LightSource light;
        public List<LightSetting> settings;
        public int settingsIndex, savedSetting;
        public float[] widthRange, bounds;
        public LightFocus focus;
        public LightPose poseOverride;
        public AudioEventInfo attach, detach, attachOverride;
    }

    public class LightRend { public string name, node, primitive; public int mesh = -1; public int[] mats; public LightGlow glow; public bool parts; public int tris; public float[] pos, rot, scale; }
    public class LightGlow { public string material, shader, blend; public int texture = -1; public float[] st, tint; public float tintScale = 1f; }
    public class LightCol { public string name, node, type; public float[] pos, rot, scale, center, size; public float radius, height; public int direction; }
    public class LightBox { public string node; public float[] pos, rot, scale, center, size; }
    public class LightSource { public string node, cookie; public float[] pos, rot, color, cookieProfile; public float intensity, range, spotAngle; public int shadows, renderMode; }
    public class LightSetting { public string name; public int laserMode, lightMode; public float[] intensity, angle; public float range; }
    public class LightFocus { public string node; public float[] pos, rot, screw; }
    public class LightPose { public float[] pos, rot; }

    // ---------------------------------------------------------------------------------------------- the lights
    internal static class F45Lights
    {
        internal const string Dir = "lights";
        internal const string Rail = "extref://footlong.base/1913Rail";
        internal const string PoseItem = "extref://footlong.base/Laser_Nstar";
        internal const string PoseGrip = "_MainGrip";
        internal const float LongPress = 0.6f;          // LaserLightAttachment: a press of 0.6 s opens the settings panel
        internal static LightsDoc Doc;
        internal static string DocError;
        internal static readonly List<F45Light> Live = new List<F45Light>();
        internal static int Built, Toggles, AttachSounds;

        /// <summary>4.3 fix (the owner's names): the names H3VR's own spawner shows for the lights (its item pages), by
        /// H3VR's ItemID. The cache holds each prefab's FVRObject DisplayName, which for four of them reads like an
        /// internal name ("KlashLight", "SureglowLight", "CompactFlashlight1", "CompactFlashlight2"). Only the shown name
        /// changes: the ItemID stays every light's identity (content ids, icon files, pose file names).</summary>
        internal static readonly Dictionary<string, string> ShownNames = new Dictionary<string, string>
        {
            { "TacticalFlashlight", "Tactical Flashlight" },
            { "KlashLight", "Klashlight" },
            { "SureglowLight", "SureGlow Light" },
            { "CompactFlashlight1", "Compact Flashlight 1" },
            { "CompactFlashlight2", "Compact Flashlight 2" },
            { "ScoutFlashlight", "Scout Flashlight" },
        };

        /// <summary>lights/lights.json, once; false (with the reason in DocError) when the cache has no flashlights</summary>
        internal static bool LoadDoc()
        {
            if (Doc != null) return true;
            if (DocError != null) return false;
            try
            {
                var p = Path.Combine(Plugin.CacheDir, Dir, "lights.json");
                if (!File.Exists(p)) { DocError = "the converted copy has no flashlights"; return false; }
                var d = Newtonsoft.Json.JsonConvert.DeserializeObject<LightsDoc>(File.ReadAllText(p));
                if (d?.lights == null || d.lights.Count == 0 || d.textures == null || d.materials == null || d.meshes == null) { DocError = "lights/lights.json is incomplete"; return false; }
                foreach (var l in d.lights) if (l != null && l.id != null && ShownNames.TryGetValue(l.id, out var shown)) l.name = shown;
                Doc = d;
                return true;
            }
            catch (Exception e) { DocError = "lights/lights.json could not be read (" + e.Message + ")"; return false; }
        }

        internal static Vector3 V3(float[] a) => Env.V3(a);
        internal static string Fmt(Vector3 v) => $"({v.x:0.####}, {v.y:0.####}, {v.z:0.####})";
        internal static Quaternion Q(float[] a) => Env.Q(a);

        /// <summary>URP's inner spot angle for H3VR's cookie: H3VR's spot takes its whole angular falloff from the cookie
        /// (profile: its brightness from the center, 0, to the cone's edge, 1). URP's falloff is ((cos a - cos o) / (cos i -
        /// cos o))^2; the inner angle i is chosen so that it is 0.5 where the cookie is at half its center brightness.
        /// Without a profile, the lamp's rule (0.6 of the outer angle) is used.</summary>
        internal static float InnerAngle(float outer, float[] profile)
        {
            if (profile == null || profile.Length < 3 || profile[0] <= 0.01f) return outer * 0.6f;
            float half = profile[0] * 0.5f, r50 = 1f;
            for (int i = 1; i < profile.Length; i++)
            {
                if (profile[i] > half) continue;
                float r0 = (i - 1) / (float)(profile.Length - 1), r1 = i / (float)(profile.Length - 1);
                float t = (profile[i - 1] - half) / Mathf.Max(1e-5f, profile[i - 1] - profile[i]);
                r50 = Mathf.Lerp(r0, r1, Mathf.Clamp01(t));
                break;
            }
            float ho = outer * 0.5f * Mathf.Deg2Rad;
            float a50 = Mathf.Atan(r50 * Mathf.Tan(ho));
            float co = Mathf.Cos(ho), c50 = Mathf.Cos(a50);
            float ci = Mathf.Min(0.99999f, co + (c50 - co) / Mathf.Sqrt(0.5f));
            float inner = 2f * Mathf.Acos(ci) * Mathf.Rad2Deg;
            return Mathf.Clamp(inner, 0f, outer - 0.01f);
        }

        /// <summary>a clip through one of H3VR's pooled sources (resources.assets PooledSource_*), at H3VR's volume (the
        /// mod's EffectsVolume is for the levels' breaking sounds, so it is not applied here)</summary>
        internal static void Play(AudioClip clip, Vector3 pos, float vol, float pitch, string pool)
        {
            if (clip == null) return;
            AudioSettings ps = null;
            Plugin.Scene?.breakables?.pools?.TryGetValue(pool ?? "GenericClose", out ps);
            var go = new GameObject("F45 sound " + clip.name);
            go.transform.position = pos;
            var src = go.AddComponent<AudioSource>();
            src.clip = clip;
            src.volume = vol;
            src.pitch = pitch;
            src.spatialBlend = 1f;
            F45Sfx.Apply(src, ps);
            src.Play();
            UnityEngine.Object.Destroy(go, clip.length / Mathf.Max(0.05f, Mathf.Abs(pitch)) + 0.5f);
            SoundsPlayed++;
            LastSound = $"{clip.name} volume {vol:F2} pitch {pitch:F2} through {pool ?? "GenericClose"}{(ps == null ? " (no pool settings)" : "")}";
        }

        internal static int SoundsPlayed;
        internal static string LastSound = "none";
    }

    /// <summary>the lights' assets for one scene (textures, materials, meshes, sounds, and the borrowed hand pose), made
    /// the first time a light is wanted there, destroyed with the scene with everything it made</summary>
    public class F45LightKit : MonoBehaviour
    {
        internal static F45LightKit Current;
        internal bool Ready, Failed;
        internal string Error, Note = "";
        internal double Seconds;
        internal Texture2D[] Textures;
        internal Material[] Mats;
        internal Mesh[] Meshes;
        internal AudioClip[] Clips;
        internal readonly List<UnityEngine.Object> Created = new List<UnityEngine.Object>();
        readonly Dictionary<string, Material> glows = new Dictionary<string, Material>();
        Texture2D white, flatNormal;
        Material fallback;
        // the borrowed grab point (Laser_Nstar's _MainGrip and its hand pose), held while this scene is up
        IContentLoadRequest<GameObject> poseReq;
        ObjectHandle<GameObject> poseHandle;
        internal GrabPoint PoseSource;
        internal Pose PoseInMount;                 // the grab point in the laser's mount frame (inverse of its attach point)
        internal Bounds PoseItemBounds;            // the laser's renderers in its mount frame
        internal Pose PocketInMount;               // the laser's Storable.PocketOrigin in its mount frame (LightStorage.cs)
        internal bool HasPocketOrigin;
        internal int MountTriggerLayer = 8;        // the layer of the game's attachments' mount triggers
        internal int MetalRestored, HiddenGlows;
        // 4.3 fix: the rail's index click of the game's own laser (its AudioProfileAttachment's IndexClick, played by the
        // game's Attachment.PlayIndexClickSound as the light steps along a rail's slots). A runtime profile with only that
        // event: its Attach and Detach are left empty (Audio.PlaySound skips an empty event), so H3VR's own attach and
        // detach sounds stay the only ones (F45Light.OnAttached)
        internal AudioProfileAttachment RailAudio;
        internal string RailAudioState = "not read";
        internal string PoseState = "not loaded";
        internal bool PoseDone;
        readonly List<F45Light> waitingForPose = new List<F45Light>();

        T Track<T>(T o) where T : UnityEngine.Object { if (o != null) Created.Add(o); return o; }

        internal static F45LightKit Ensure(bool now)
        {
            var scene = SceneManager.GetActiveScene();
            if (Current != null && Current.gameObject.scene == scene) { if (now && !Current.Ready && !Current.Failed) Current.LoadNow(); return Current; }
            if (Current != null) { Destroy(Current.gameObject); Current = null; }
            if (!scene.IsValid() || !F45Lights.LoadDoc()) return null;
            var go = new GameObject("F45Redux (flashlights)");
            SceneManager.MoveGameObjectToScene(go, scene);
            var k = go.AddComponent<F45LightKit>();
            Current = k;
            k.StartPose(now);
            if (now) k.LoadNow();
            else k.StartCoroutine(k.Load(false));
            return k;
        }

        bool loading;
        void LoadNow() { if (loading) return; var e = Load(true); while (e.MoveNext()) { } }

        IEnumerator Load(bool now)
        {
            if (loading) yield break;
            loading = true;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var doc = F45Lights.Doc;
            Task<Dictionary<string, byte[]>> read;
            try
            {
                if (Materials.FootlongStandard() == null) throw new InvalidOperationException("the game's shader '" + Materials.ShaderName + "' is not loaded");
                var dir = Plugin.CacheDir;
                var names = new List<string> { F45Lights.Dir + "/meshes.bin" };
                names.AddRange(doc.textures.Select(t => t.file));
                if (doc.sfx != null) names.AddRange(doc.sfx.Select(s => s.file));
                Func<Dictionary<string, byte[]>> readAll = () =>
                {
                    var dd = new Dictionary<string, byte[]>();
                    foreach (var n in names) if (!dd.ContainsKey(n)) dd[n] = File.ReadAllBytes(Path.Combine(dir, n));
                    return dd;
                };
                read = now ? Task.FromResult(readAll()) : Task.Run(readAll);
            }
            catch (Exception e) { Fail(e); yield break; }
            while (!read.IsCompleted) yield return null;
            try
            {
                if (read.IsFaulted) throw read.Exception.GetBaseException();
                var files = read.Result;
                white = Track(new Texture2D(4, 4, TextureFormat.RGBA32, false) { name = "F45 lights white" });
                var px = new Color32[16];
                for (int i = 0; i < 16; i++) px[i] = new Color32(255, 255, 255, 255);
                white.SetPixels32(px); white.Apply(false, true);
                flatNormal = Track(new Texture2D(4, 4, TextureFormat.RGBA32, false, true) { name = "F45 lights flat normal" });
                for (int i = 0; i < 16; i++) px[i] = new Color32(128, 128, 128, 128);
                flatNormal.SetPixels32(px); flatNormal.Apply(false, true);
                Textures = new Texture2D[doc.textures.Count];
                foreach (var t in doc.textures)
                    if (t.id >= 0 && t.id < Textures.Length) Textures[t.id] = Track(Assets.Texture(files[t.file], "F45 " + t.name));
                Mats = new Material[doc.materials.Count];
                foreach (var m in doc.materials)
                {
                    if (m.id < 0 || m.id >= Mats.Length) continue;
                    // 4.3 fix: the levels' rule turns H3VR's dark metals into painted steel (the levels' reflections do not
                    // reach them). A light is a held item like the game's guns, which are metal: its metal map is used as
                    // H3VR has it (orm[2] 1 multiplies the map's metal). Only a metal set by a float (the Scout's lens) stays off.
                    if (m.pbr >= 0 && m.orm != null && m.orm.Length == 3 && m.orm[2] == 0f && (m.notes ?? "").Contains("metal off"))
                    {
                        m.orm = new[] { m.orm[0], m.orm[1], 1f };
                        MetalRestored++;
                    }
                    Mats[m.id] = Track(Materials.Make(m, Textures, white, flatNormal));
                }
                var bin = files[F45Lights.Dir + "/meshes.bin"];
                Meshes = new Mesh[doc.meshes.Count];
                foreach (var mi in doc.meshes)
                    if (mi.id >= 0 && mi.id < Meshes.Length) Meshes[mi.id] = Track(Assets.Mesh(bin, mi, false));
                Clips = new AudioClip[doc.sfx?.Count ?? 0];
                if (doc.sfx != null)
                    foreach (var s in doc.sfx)
                        if (s.id >= 0 && s.id < Clips.Length && files.TryGetValue(s.file, out var wav)) Clips[s.id] = Track(Wav.ToClip(wav, "F45 " + s.name));
                Ready = true;
                Seconds = sw.Elapsed.TotalSeconds;
                Note = $"{Textures.Length} textures, {Mats.Length} materials, {Meshes.Length} meshes, {Clips.Length} sounds in {Seconds:F2} s";
                Plugin.Log.LogInfo("[F45] flashlights: parts loaded for this level: " + Note);
            }
            catch (Exception e) { Fail(e); }
        }

        void Fail(Exception e)
        {
            Failed = true;
            Error = e.Message;
            Plugin.Log.LogError("[F45] flashlights: their parts could not be loaded: " + e);
        }

        // ------------------------------------------------------------------------------------------ the borrowed pose
        void StartPose(bool now)
        {
            try
            {
                var def = ExternalReference<ItemDef>.Create(F45Lights.PoseItem).GetAsset();
                if (def == null) { PoseState = "the game's Laser_Nstar is not in the content system: the lights are held where the hand takes them"; PoseDone = true; return; }
                poseReq = def.Prefab.GetHandleAsync();
                if (now && !poseReq.Completed) poseReq.WaitForCompletionSynchronously();
                PollPose();
            }
            catch (Exception e) { PoseState = "loading the laser's hand pose: " + e.Message; PoseDone = true; }
        }

        void Update() { if (!PoseDone) PollPose(); PoseFiles.Poll(); }     // PoseFiles: the lights' pose files in every level

        void PollPose()
        {
            if (PoseDone || poseReq == null || !poseReq.Completed) return;
            PoseDone = true;
            try
            {
                poseHandle = poseReq.Handle;
                var prefab = poseHandle?.Object;
                if (prefab == null) { PoseState = "the laser's prefab did not load: the lights are held where the hand takes them"; return; }
                ReadRailAudio(prefab);
                var src = prefab.GetComponentsInChildren<GrabPoint>(true).FirstOrDefault(g => g != null && g.mainPose != null && g.name == F45Lights.PoseGrip)
                          ?? prefab.GetComponentsInChildren<GrabPoint>(true).FirstOrDefault(g => g != null && g.mainPose != null);
                var att = prefab.GetComponent<Attachment>();
                if (src == null || att == null || att.AttachPoints == null || att.AttachPoints.Length == 0) { PoseState = "the laser has no grab point with a pose: the lights are held where the hand takes them"; return; }
                var ap = att.AttachPoints[0].Point;
                var apPose = new Pose(ap.localPosition, ap.localRotation);
                var inv = Quaternion.Inverse(apPose.rotation);
                var root = prefab.transform;
                var gpPos = root.InverseTransformPoint(src.transform.position);
                var gpRot = Quaternion.Inverse(root.rotation) * src.transform.rotation;
                PoseInMount = new Pose(inv * (gpPos - apPose.position), inv * gpRot);
                bool any = false; var bb = new Bounds();
                foreach (var mf in prefab.GetComponentsInChildren<MeshFilter>(true))
                {
                    var mr = mf.GetComponent<MeshRenderer>();
                    if (mf.sharedMesh == null || mr == null || !mr.enabled) continue;
                    var mb = mf.sharedMesh.bounds;
                    for (int i = 0; i < 8; i++)
                    {
                        var c = mb.center + Vector3.Scale(mb.extents, new Vector3((i & 1) != 0 ? 1 : -1, (i & 2) != 0 ? 1 : -1, (i & 4) != 0 ? 1 : -1));
                        var p = inv * (root.InverseTransformPoint(mf.transform.TransformPoint(c)) - apPose.position);
                        if (!any) { bb = new Bounds(p, Vector3.zero); any = true; } else bb.Encapsulate(p);
                    }
                }
                PoseItemBounds = bb;
                // the laser's pocket picture origin, in the same frame (F45LightStorage.Place)
                var st = prefab.GetComponent<Storable>();
                if (st != null && st.PocketOrigin != null)
                {
                    PocketInMount = new Pose(inv * (st.PocketOrigin.localPosition - apPose.position), inv * st.PocketOrigin.localRotation);
                    HasPocketOrigin = true;
                }
                var trig = prefab.GetComponentsInChildren<Collider>(true).FirstOrDefault(c => c != null && c.isTrigger && c.gameObject != prefab);
                if (trig != null) MountTriggerLayer = trig.gameObject.layer;
                PoseSource = src;
                PoseState = $"Laser_Nstar/{src.name} (pose {src.mainPose.name}); in the rail's frame at {F45Lights.Fmt(PoseInMount.position)}, laser body {bb.size.x * 1000f:0} x {bb.size.y * 1000f:0} x {bb.size.z * 1000f:0} mm; mount trigger layer {MountTriggerLayer}";
                Plugin.Log.LogInfo("[F45] flashlights: hand pose borrowed: " + PoseState);
                foreach (var l in waitingForPose) if (l != null) { l.AddGrip(this); F45LightStorage.Place(this, l); }
                waitingForPose.Clear();
            }
            catch (Exception e) { PoseState = "reading the laser's hand pose: " + e.Message; Plugin.Log.LogWarning("[F45] flashlights: " + PoseState); }
        }

        static readonly FieldInfo AudioRefField = typeof(Attachment).GetField("_audioAttachment", BindingFlags.Instance | BindingFlags.NonPublic);
        internal static readonly FieldInfo AudioUsedField = typeof(Attachment).GetField("_audioAttachmentDeserialized", BindingFlags.Instance | BindingFlags.NonPublic);

        void ReadRailAudio(GameObject prefab)
        {
            try
            {
                var att = prefab.GetComponent<Attachment>();
                if (att == null || AudioRefField == null || AudioUsedField == null) { RailAudioState = "the laser's attachment audio is not where this mod knows it"; return; }
                var r = (ExternalReference<AudioProfileAttachment>)AudioRefField.GetValue(att);
                if (!r.TryGetAsset(out var game) || game == null) { RailAudioState = "the laser has no attachment audio profile"; return; }
                RailAudio = Track(ScriptableObject.CreateInstance<AudioProfileAttachment>());
                RailAudio.name = "F45 flashlight rail clicks";
                RailAudio.hideFlags = HideFlags.DontUnloadUnusedAsset;
                typeof(AudioProfileAttachment).GetField("_indexClick", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(RailAudio, game.IndexClick);
                RailAudioState = $"the index click of {game.name} (the game laser's profile); attach and detach are H3VR's own";
                Plugin.Log.LogInfo("[F45] flashlights: rail clicks: " + RailAudioState);
            }
            catch (Exception e) { RailAudio = null; RailAudioState = "reading the laser's rail clicks: " + e.Message; Plugin.Log.LogWarning("[F45] flashlights: " + RailAudioState); }
        }

        internal void WhenPose(F45Light l) { if (PoseDone) { if (PoseSource != null) l.AddGrip(this); } else waitingForPose.Add(l); }

        // ------------------------------------------------------------------------------------------ materials
        internal Material Glow(LightGlow g)
        {
            string key = g.texture + "|" + g.blend + "|" + string.Join(",", (g.tint ?? new float[0]).Select(v => v.ToString("R")).ToArray());
            if (glows.TryGetValue(key, out var m) && m != null) return m;
            var sh = F45Fx.ParticleShader();
            if (sh == null) return null;
            m = Track(F45Fx.Template != null && F45Fx.Template.shader == sh ? new Material(F45Fx.Template) : new Material(sh));
            m.name = "F45 glow " + g.material;
            var tex = g.texture >= 0 && Textures != null && g.texture < Textures.Length ? Textures[g.texture] : null;
            var t = g.tint ?? new[] { 1f, 1f, 1f, 1f };
            // Unity's legacy particle shaders (H3VR's Alloy particle shaders follow them): 2 x tint x texture
            var c = new Color(t[0] * g.tintScale, t[1] * g.tintScale, t[2] * g.tintScale, Mathf.Clamp01(t[3] * g.tintScale));
            if (tex != null) { m.mainTexture = tex; if (m.HasProperty("_BaseMap")) m.SetTexture("_BaseMap", tex); }
            else { m.mainTexture = white; if (m.HasProperty("_BaseMap")) m.SetTexture("_BaseMap", white); }
            if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", c);
            if (m.HasProperty("_Color")) m.SetColor("_Color", c);
            if (g.st != null && g.st.Length == 4) { m.mainTextureScale = new Vector2(g.st[0], g.st[1]); m.mainTextureOffset = new Vector2(g.st[2], g.st[3]); }
            bool add = g.blend == "additive";
            if (m.HasProperty("_Surface")) m.SetFloat("_Surface", 1f);
            if (m.HasProperty("_Blend")) m.SetFloat("_Blend", add ? 2f : 0f);
            if (m.HasProperty("_SrcBlend")) m.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
            if (m.HasProperty("_DstBlend")) m.SetFloat("_DstBlend", (float)(add ? BlendMode.One : BlendMode.OneMinusSrcAlpha));
            if (m.HasProperty("_SrcBlendAlpha")) m.SetFloat("_SrcBlendAlpha", (float)BlendMode.One);
            if (m.HasProperty("_DstBlendAlpha")) m.SetFloat("_DstBlendAlpha", (float)(add ? BlendMode.One : BlendMode.OneMinusSrcAlpha));
            m.DisableKeyword("_ALPHAPREMULTIPLY_ON"); m.DisableKeyword("_ALPHAMODULATE_ON");
            m.DisableKeyword("_ALPHATEST_ON"); m.DisableKeyword("_EMISSION");
            if (m.HasProperty("_AlphaClip")) m.SetFloat("_AlphaClip", 0f);
            if (m.HasProperty("_ZWrite")) m.SetFloat("_ZWrite", 0f);
            if (m.HasProperty("_ColorMode")) m.SetFloat("_ColorMode", 0f);
            if (m.HasProperty("_Cull")) m.SetFloat("_Cull", 2f);
            foreach (var k in F45Fx.ViewKeywords) m.DisableKeyword(k);
            if (m.HasProperty("_CameraFadingEnabled")) m.SetFloat("_CameraFadingEnabled", 0f);
            if (m.HasProperty("_CameraFadeParams")) m.SetVector("_CameraFadeParams", new Vector4(0f, 1e6f, 0f, 0f));
            if (m.HasProperty("_SoftParticlesEnabled")) m.SetFloat("_SoftParticlesEnabled", 0f);
            if (m.HasProperty("_SoftParticleFadeParams")) m.SetVector("_SoftParticleFadeParams", Vector4.zero);
            if (m.HasProperty("_DistortionEnabled")) m.SetFloat("_DistortionEnabled", 0f);
            if (m.HasProperty("_FlipbookBlending")) m.SetFloat("_FlipbookBlending", 0f);
            m.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            m.SetOverrideTag("RenderType", "Transparent");
            m.renderQueue = (int)RenderQueue.Transparent;
            glows[key] = m;
            return m;
        }

        readonly Dictionary<string, Mesh> primitives = new Dictionary<string, Mesh>();

        /// <summary>one of Unity's built-in meshes by name (LevelBuilder.Primitive's way)</summary>
        Mesh Primitive(string name)
        {
            if (primitives.TryGetValue(name, out var m)) return m;
            m = null;
            try { m = Resources.GetBuiltinResource<Mesh>(name + ".fbx"); } catch (Exception) { }
            if (m == null && Enum.TryParse(name, out PrimitiveType pt))
            {
                var tmp = GameObject.CreatePrimitive(pt);
                m = tmp.GetComponent<MeshFilter>().sharedMesh;
                Destroy(tmp);
            }
            primitives[name] = m;
            return m;
        }

        Material Fallback()
        {
            if (fallback != null) return fallback;
            fallback = Track(Materials.Make(new MatInfo { name = "fallback", template = "PBR", color = new[] { 0.5f, 0.5f, 0.5f, 1f }, fallback = true }, Textures ?? new Texture2D[0], white, flatNormal));
            return fallback;
        }

        // ------------------------------------------------------------------------------------------ building one
        static readonly BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

        static void SetField(object o, string name, object value)
        {
            for (var t = o.GetType(); t != null; t = t.BaseType)
            {
                var f = t.GetField(name, Any);
                if (f != null) { f.SetValue(o, value); return; }
            }
            throw new MissingFieldException(o.GetType().FullName, name);
        }

        /// <summary>one of H3VR's lights as an H3VR2 attachment, switched off as H3VR spawns it (SettingsIndex 0).
        /// live: one the player has (in F45Lights.Live, removed with Clear Everything), not an icon's model.</summary>
        internal F45Light Build(LightDef d, Vector3 pos, Quaternion rot, bool live)
        {
            if (!Ready) throw new InvalidOperationException(Error ?? "the flashlights' parts are not loaded");
            var go = new GameObject(d.name);
            go.SetActive(false);
            SceneManager.MoveGameObjectToScene(go, gameObject.scene);
            go.transform.SetPositionAndRotation(pos, rot);
            var t = go.transform;
            // the body and the LightParts object (switched off: the light starts off)
            var parts = new GameObject(string.IsNullOrEmpty(d.partsNode) ? "LightParts" : d.partsNode);
            parts.transform.SetParent(t, false);
            parts.SetActive(false);
            var model = new GameObject("Model");
            model.transform.SetParent(t, false);
            int tris = 0;
            foreach (var r in d.renderers)
            {
                // 4.3 fix: H3VR's lens glow (Unity's sphere with Alloy/Particles/Additive "Sparks": no texture, tint 1, 0.926,
                // 0.618 times 2, additive, no rim or distance fade) is a full-strength ellipsoid that stands 7 mm out of the
                // lens. H3VR's bloom made it read as a glowing lens; drawn without it, it is a solid white ball. No shader the
                // game or the mod has gives that bloom, so it is left out. The volumetric cone (alpha 0.17 to 0.37) stays.
                if (r.glow != null && r.primitive != null) { HiddenGlows++; continue; }
                var mesh = r.primitive != null ? Primitive(r.primitive) : r.mesh >= 0 && Meshes != null && r.mesh < Meshes.Length ? Meshes[r.mesh] : null;
                if (mesh == null) continue;
                var rg = new GameObject(r.name);
                rg.transform.SetParent(r.parts ? parts.transform : model.transform, false);
                if (r.primitive != null)
                {
                    // one of Unity's own meshes, placed as in H3VR's prefab (the others are stored in the root's space)
                    rg.transform.localPosition = F45Lights.V3(r.pos);
                    rg.transform.localRotation = F45Lights.Q(r.rot);
                    rg.transform.localScale = r.scale != null ? F45Lights.V3(r.scale) : Vector3.one;
                }
                rg.AddComponent<MeshFilter>().sharedMesh = mesh;
                var mr = rg.AddComponent<MeshRenderer>();
                var mats = new Material[Mathf.Max(1, r.mats?.Length ?? 1)];
                for (int i = 0; i < mats.Length; i++)
                {
                    int mi = r.mats != null && i < r.mats.Length ? r.mats[i] : -1;
                    mats[i] = r.glow != null ? Glow(r.glow) : mi >= 0 && Mats != null && mi < Mats.Length && Mats[mi] != null ? Mats[mi] : Fallback();
                }
                mr.sharedMaterials = mats;
                mr.shadowCastingMode = r.glow != null ? ShadowCastingMode.Off : ShadowCastingMode.On;
                if (r.glow != null) { mr.lightProbeUsage = LightProbeUsage.Off; mr.reflectionProbeUsage = ReflectionProbeUsage.Off; }
                tris += r.tris;
            }
            // the light (H3VR's Light under its LightParts)
            var L = d.light;
            var lgo = new GameObject("Light");
            lgo.transform.SetParent(parts.transform, false);
            lgo.transform.localPosition = F45Lights.V3(L.pos);
            lgo.transform.localRotation = F45Lights.Q(L.rot);
            var light = lgo.AddComponent<Light>();
            light.type = LightType.Spot;
            light.color = new Color(L.color[0], L.color[1], L.color[2], 1f);
            light.intensity = L.intensity;
            light.range = L.range;
            light.spotAngle = L.spotAngle;
            light.innerSpotAngle = F45Lights.InnerAngle(L.spotAngle, L.cookieProfile);
            light.shadows = LightShadows.None;
            light.renderMode = LightRenderMode.Auto;
            // physics: H3VR's boxes, capsules, and spheres (Default layer, as the game's own attachments)
            var phys = new GameObject("Phys");
            phys.transform.SetParent(t, false);
            foreach (var c in d.colliders)
            {
                var cg = new GameObject(c.name);
                cg.transform.SetParent(phys.transform, false);
                cg.transform.localPosition = F45Lights.V3(c.pos);
                cg.transform.localRotation = F45Lights.Q(c.rot);
                cg.transform.localScale = F45Lights.V3(c.scale);
                switch (c.type)
                {
                    case "box": var b = cg.AddComponent<BoxCollider>(); b.center = F45Lights.V3(c.center); b.size = F45Lights.V3(c.size); break;
                    case "sphere": var s = cg.AddComponent<SphereCollider>(); s.center = F45Lights.V3(c.center); s.radius = c.radius; break;
                    case "capsule": var k = cg.AddComponent<CapsuleCollider>(); k.center = F45Lights.V3(c.center); k.radius = c.radius; k.height = c.height; k.direction = c.direction; break;
                }
            }
            // the mount trigger: H3VR's attach sensor box, on the layer of the game's own attachments' mount triggers
            BoxCollider trig = null;
            if (d.sensor != null)
            {
                var sg = new GameObject("_MountTrigger") { layer = MountTriggerLayer };
                sg.transform.SetParent(t, false);
                sg.transform.localPosition = F45Lights.V3(d.sensor.pos);
                sg.transform.localRotation = F45Lights.Q(d.sensor.rot);
                sg.transform.localScale = F45Lights.V3(d.sensor.scale);
                trig = sg.AddComponent<BoxCollider>();
                trig.isTrigger = true;
                trig.center = F45Lights.V3(d.sensor.center);
                trig.size = F45Lights.V3(d.sensor.size);
            }
            // the game's components, in the order of its own attachments' prefabs; H3VR's body (mass and drag)
            var rb = go.AddComponent<Rigidbody>();
            rb.mass = d.mass > 0f ? d.mass : 0.2f;
            rb.linearDamping = d.drag;
            rb.angularDamping = d.angularDrag;
            rb.useGravity = true;
            var vrb = go.AddComponent<VirtualRigidbody>();
            SetField(vrb, "_mass", rb.mass);
            SetField(vrb, "overrideItemMass", true);             // no ItemDef on the object: its mass for recoil is H3VR's
            SetField(vrb, "itemMassOverride", rb.mass * 1000f);
            var inter = go.AddComponent<Interactable>();
            try { SetField(inter, "twoHandGrabAllowed", true); } catch (Exception) { }
            var thr = go.AddComponent<Throwable>();
            thr.distantGrabbable = true;
            var att = go.AddComponent<Attachment>();
            SetField(att, "_attachmentType", Attachment.AttachmentType.LaserLight);
            float zMin = d.bounds != null && d.bounds.Length == 6 ? Mathf.Min(0f, d.bounds[2]) : -0.03f;
            float zMax = d.bounds != null && d.bounds.Length == 6 ? Mathf.Max(0f, d.bounds[5]) : 0.03f;
            var ap = Attachment.AttachPoint.Default();
            ap.Shape = AttachmentShape.Rail;
            ap.RailDimensions = new Vector2(zMin, zMax);
            ap.ThreadLength = 0f;
            ap.CompatibleMounts = new[] { ExternalReference<MountTypeDef>.Create(F45Lights.Rail) };
            ap.Point = new LocalPoint(Vector3.zero, Quaternion.identity);
            att.AttachPoints = new[] { ap };
            SetField(att, "_triggerColliders", trig != null ? new Collider[] { trig } : new Collider[0]);
            var fl = go.AddComponent<F45Light>();
            fl.Init(this, d, light, parts, att, inter, rb, live);
            // the hand pose, when the laser's prefab is in (now, or as soon as it is)
            if (PoseDone && PoseSource != null) fl.AddGrip(this, false);
            // 4.3 fix: stored as the game's laser (LightStorage.cs), a light the player has only; its definition after Awake
            if (live) F45LightStorage.Add(this, fl);
            go.SetActive(true);
            if (live) F45LightStorage.Fit(fl);
            if (!PoseDone) WhenPose(fl);
            F45Lights.Built++;
            fl.Tris = tris;
            return fl;
        }

        /// <summary>4.3, the developer build's "leaving" switch (src\Teardown.cs): every asset made so far, now</summary>
        internal int DestroyAssetsNow()
        {
            int n = F45Teardown.DestroyNow(Created);
            Created.Clear();
            glows.Clear();
            return n;
        }

        void OnDestroy()
        {
            // 4.3: the assets, and then the laser's prefab, go a few frames after the next scene has loaded
            // (src\Teardown.cs): the last handle of the laser unloads its bundle (AssetBundle.Unload(true)) at once
            var req = poseReq;
            var handle = poseHandle;
            poseReq = null;
            poseHandle = null;
            F45Teardown.Dispose(Created, (n, when) =>
            {
                try
                {
                    if (handle == null && req != null)
                    {
                        if (!req.Completed) req.WaitForCompletionSynchronously();
                        handle = req.Handle;
                    }
                    if (handle != null) handle.Release();
                }
                catch (Exception e) { Plugin.Log.LogWarning("[F45] flashlights: releasing the laser's prefab: " + e.Message); }
                return $"flashlights: {n} created assets destroyed {when}{(handle != null ? ", the laser's prefab released" : "")}";
            });
            Created.Clear();
            glows.Clear();
            if (Current == this) Current = null;
        }
    }

    /// <summary>one light: H3VR's LaserLightAttachment as far as a flashlight uses it (settings, the tap to switch, the
    /// click sounds), and the attach and detach sounds of H3VR's FVRFireArmAttachmentInterface</summary>
    public class F45Light : MonoBehaviour, IAttachmentModifier
    {
        internal LightDef Def;
        internal F45LightKit Kit;
        internal Light Light;
        internal GameObject Parts;
        internal Attachment Att;
        internal Interactable Inter;
        /// <summary>its own body while it is loose (the game removes it while the light is part of a gun, and makes it again)</summary>
        internal Rigidbody RB => GetComponent<Rigidbody>();
        internal readonly List<GrabPoint> Grips = new List<GrabPoint>();
        internal int SettingsIndex, SavedSetting = 1;
        internal float WidthLerp = 0f;       // Flashlight_Focus: 0 at H3VR's start (the bezel is not rebuilt)
        internal bool LiveItem;
        internal int Tris, TogglesDone, LongPresses;
        internal string GripNote = "free hold (the laser's hand pose is not loaded)";
        // 4.3 fix: in the player's storage as the game's laser (LightStorage.cs); null when it is not storable
        internal Storable Storable;
        internal ItemStorableDef StorableDef;
        internal string StorageNote = "not storable (not a light the player has)", PocketNote = "none";
        internal InteractionHand LastHand;
        bool buttonHeld, firedSincePress;
        float buttonHeldTime;
        bool wasHeld;

        internal void Init(F45LightKit kit, LightDef d, Light light, GameObject parts, Attachment att, Interactable inter, Rigidbody rb, bool live)
        {
            Kit = kit; Def = d; Light = light; Parts = parts; Att = att; Inter = inter; LiveItem = live;
            SettingsIndex = Mathf.Clamp(d.settingsIndex, 0, Mathf.Max(0, d.settings.Count - 1));
            SavedSetting = d.settings.Count > 0 ? Mathf.Clamp(d.savedSetting, 0, d.settings.Count - 1) : 0;
            UpdateParams();
        }

        void Awake() { }

        void Start()
        {
            F45LightStorage.Fit(this);       // in case it was switched on later than its Build
            if (Att != null)
            {
                Att.RegisterAttachmentModifier(this);
                Att.OnAttached += OnAttached;
                Att.OnDetached += OnDetached;
            }
            if (LiveItem && !F45Lights.Live.Contains(this)) F45Lights.Live.Add(this);
        }

        void OnDestroy()
        {
            if (Att != null)
            {
                try { Att.UnregisterAttachmentModifier(this); Att.OnAttached -= OnAttached; Att.OnDetached -= OnDetached; } catch (Exception) { }
            }
            F45Lights.Live.Remove(this);
        }

        /// <summary>the borrowed grab point, placed on this light as it sits on the game's laser: the laser's grab point
        /// in its rail frame, moved with the bodies' centers and scaled with their heights above the rail</summary>
        internal void AddGrip(F45LightKit kit, bool afterActivation = true)
        {
            var src = kit.PoseSource;
            if (src == null || Grips.Count > 0 || Inter == null) return;
            var b = Def.bounds;
            var ours = new Bounds();
            ours.SetMinMax(new Vector3(b[0], b[1], b[2]), new Vector3(b[3], b[4], b[5]));
            var lb = kit.PoseItemBounds;
            var p = kit.PoseInMount.position;
            float hLaser = Mathf.Max(1e-3f, lb.max.y - Mathf.Max(0f, lb.min.y));
            float hOurs = Mathf.Max(1e-3f, ours.max.y - Mathf.Max(0f, ours.min.y));
            var pos = new Vector3(ours.center.x + (p.x - lb.center.x),
                                  Mathf.Max(0f, ours.min.y) + (p.y - Mathf.Max(0f, lb.min.y)) * hOurs / hLaser,
                                  ours.center.z + (p.z - lb.center.z));
            var go = new GameObject("F45 grip");
            go.SetActive(false);
            go.transform.SetParent(transform, false);
            go.transform.localPosition = pos;
            go.transform.localRotation = kit.PoseInMount.rotation;
            var gp = go.AddComponent<GrabPoint>();
            CopyGrabPoint(src, gp);
            PoseFiles.Use(gp, Def.id + "_Grip");          // a pose file <light id>_Grip.json replaces the laser's pose on it
            go.SetActive(true);
            // before the object's activation: into the list only (Interactable.Awake makes itself the grab point's parent
            // interactable, as for a prefab's grab points; AddGrabPoint would make it so twice)
            if (!afterActivation && GrabPointsField != null && GrabPointsField.GetValue(Inter) is List<GrabPoint> list) list.Add(gp);
            else Inter.AddGrabPoint(gp);
            Grips.Add(gp);
            // the attachment hides its grab points while mounted unless a modifier allows them (Attachment.Awake hooks the
            // ones present then; a grip added later is hooked the same way)
            if (afterActivation)
            {
                try
                {
                    var mod = typeof(Attachment).GetMethod("GrabPointEnabledModifier", BindingFlags.Instance | BindingFlags.NonPublic);
                    var del = (GrabPoint.GrabEnabledModifier)Delegate.CreateDelegate(typeof(GrabPoint.GrabEnabledModifier), Att, mod);
                    gp.AddGrabEnabledModifier(del);
                }
                catch (Exception e) { Plugin.Log.LogWarning("[F45] flashlights: hooking a late grip: " + e.Message); }
            }
            GripNote = $"Laser_Nstar/{src.name} (pose {src.mainPose.name}) at {F45Lights.Fmt(pos)} m";
        }

        static readonly FieldInfo GrabPointsField = typeof(Interactable).GetField("grabPoints", BindingFlags.Instance | BindingFlags.NonPublic);

        static readonly string[] skipFields = { "holdingHands", "hoveringHands", "parentInteractables", "grabVolume", "useGrabVolume", "isolateInteraction", "CannotHoldObjectOnItsOwn" };

        static void CopyGrabPoint(GrabPoint src, GrabPoint dst)
        {
            foreach (var f in typeof(GrabPoint).GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
            {
                if (skipFields.Contains(f.Name) || typeof(Delegate).IsAssignableFrom(f.FieldType)) continue;
                bool serialized = (f.IsPublic && !f.IsNotSerialized) || f.GetCustomAttribute<SerializeField>() != null;
                if (!serialized) continue;
                try { f.SetValue(dst, f.GetValue(src)); } catch (Exception) { }
            }
            dst.useGrabVolume = false;
        }

        // ------------------------------------------------------------------------------------------ IAttachmentModifier
        /// <summary>H3VR lets the hand take a mounted light (its interface) directly; H3VR2's own lasers need the laser grab</summary>
        public bool AllowDirectGrab(GrabPoint gp) => gp != null && Grips.Contains(gp);
        public bool DetachBlocked(Attachment attachment) => false;
        public bool AttachBlocked(Attachment attachment) => false;

        // ------------------------------------------------------------------------------------------ switching
        /// <summary>the hand holding this light, mounted or not (4.3 fix, the owner's rule, as the game's own lasers): by
        /// the hand's own grab (its grab point is one of this light's, or, without one, it holds this light's Interactable),
        /// so a hold carried through a snap onto a rail or off it (the game re-grabs the gun's compound body with the same
        /// grab point) keeps counting. Holding the gun by its own grip does not switch the light, as the game's lasers.</summary>
        internal InteractionHand HoldingHand()
        {
            var p = Singleton<Player>.I;
            if (p != null)
                foreach (var h in new[] { p.RightInteractionHand, p.LeftInteractionHand })
                {
                    if (h == null || !h.IsHoldingSomething) continue;
                    var gp = h.grabInfo.grabPoint;
                    if (gp != null ? Grips.Contains(gp) : h.HoldingInteractable == Inter) return h;
                }
            foreach (var g in Grips)
                if (g != null && g.IsBeingHeld && g.MainHoldingHand != null) return g.MainHoldingHand;
            return null;
        }

        bool railAudioSet;

        void Update()
        {
            // the rail clicks: Attachment.Start reads its own (empty) profile reference, so the profile is given after it
            if (!railAudioSet && Kit != null && Kit.RailAudio != null && Att != null && F45LightKit.AudioUsedField != null)
            {
                try
                {
                    if (F45LightKit.AudioUsedField.GetValue(Att) == null)
                    {
                        F45LightKit.AudioUsedField.SetValue(Att, Kit.RailAudio);
                        Kit.RailAudio.LoadSampleData();      // Attachment.OnDestroy releases it, once per light
                    }
                }
                catch (Exception e) { Plugin.Log.LogWarning("[F45] flashlights: rail clicks: " + e.Message); }
                railAudioSet = true;
            }
            var hand = HoldingHand();
            if (hand == null)
            {
                // LaserLightAttachment.EndInteraction
                if (wasHeld) { firedSincePress = false; buttonHeld = false; buttonHeldTime = 0f; wasHeld = false; }
                return;
            }
            wasHeld = true;
            LastHand = hand;
            var input = Singleton<Footlong.Input>.I;
            if (input == null) return;
            bool pressed = input.GetButton(Footlong.Input.XRKeyCode.Secondary, hand.xrHand);
            bool up = input.GetButtonUp(Footlong.Input.XRKeyCode.Secondary, hand.xrHand);
            Step(pressed, up, Time.deltaTime);
        }

        /// <summary>LaserLightAttachment.UpdateInteraction for one frame (streamlined input: the upper face button)</summary>
        internal void Step(bool pressed, bool up, float dt)
        {
            if (Def.settings.Count <= 1) return;           // LaserLightUI shows no Setting option: nothing to switch
            if (pressed) buttonHeld = true;
            if (up)
            {
                buttonHeld = false;
                if (buttonHeldTime < F45Lights.LongPress) ToggleSavedSettingActive();
                buttonHeldTime = 0f;
                buttonHeld = false;
            }
            if (buttonHeld && !firedSincePress)
            {
                buttonHeldTime += dt;
                if (buttonHeldTime >= F45Lights.LongPress)
                {
                    buttonHeld = false;
                    firedSincePress = true;
                    // H3VR opens its settings panel (LaserLightUI) here, with the click sound; the panel is not rebuilt
                    LongPresses++;
                    PlayToggle(true);
                }
            }
        }

        /// <summary>LaserLightAttachment.ToggleSavedSettingActive: Off and the saved setting, with the click or the clack</summary>
        internal void ToggleSavedSettingActive()
        {
            if (SettingsIndex == 0)
            {
                SettingsIndex = SavedSetting;
                PlayToggle(true);
            }
            else
            {
                SavedSetting = SettingsIndex;
                SettingsIndex = 0;
                PlayToggle(false);
            }
            TogglesDone++;
            F45Lights.Toggles++;
            UpdateParams();
        }

        internal bool IsOn => Parts != null && Parts.activeSelf && Light != null && Light.isActiveAndEnabled;

        void PlayToggle(bool click)
        {
            var t = F45Lights.Doc?.toggle;
            var ev = t == null ? null : click ? t.click : t.clack;
            PlayEvent(ev, F45Lights.Doc?.pool);
        }

        void PlayEvent(AudioEventInfo ev, string pool, AudioEventInfo over = null)
        {
            try
            {
                if (ev?.clips == null || ev.clips.Length == 0 || Kit?.Clips == null) return;
                int id = ev.clips[UnityEngine.Random.Range(0, ev.clips.Length)];
                if (id < 0 || id >= Kit.Clips.Length) return;
                var vr = over?.volume ?? ev.volume; var pr = over?.pitch ?? ev.pitch;
                float vol = vr != null && vr.Length == 2 ? UnityEngine.Random.Range(vr[0], vr[1]) : 1f;
                float pitch = pr != null && pr.Length == 2 ? UnityEngine.Random.Range(pr[0], pr[1]) : 1f;
                F45Lights.Play(Kit.Clips[id], transform.position, vol, pitch, pool);
            }
            catch (Exception e) { Plugin.Log.LogWarning("[F45] flashlight sound: " + e.Message); }
        }

        /// <summary>LaserLightAttachment.UpdateParams, the light half (no laser on a flashlight)</summary>
        internal void UpdateParams()
        {
            if (Def.settings.Count == 0 || Light == null || Parts == null) return;
            var s = Def.settings[Mathf.Clamp(SettingsIndex, 0, Def.settings.Count - 1)];
            UpdateIntensityWidth(s);
            bool on = s.lightMode == 1 || s.lightMode == 3;      // LightVisibleContinuous, LightIRContinuous (none of these has IR)
            Light.gameObject.SetActive(on);
            Parts.SetActive(on);
        }

        /// <summary>LaserLightAttachment.UpdateFlashLightIntensityWidth</summary>
        void UpdateIntensityWidth(LightSetting s)
        {
            Light.spotAngle = Mathf.Lerp(s.angle[0], s.angle[1], WidthLerp);
            Light.innerSpotAngle = F45Lights.InnerAngle(Light.spotAngle, Def.light.cookieProfile);
            Light.intensity = Mathf.Lerp(s.intensity[0], s.intensity[1], WidthLerp);
            Light.range = s.range;
        }

        internal LightSetting Current => Def.settings[Mathf.Clamp(SettingsIndex, 0, Def.settings.Count - 1)];

        // ------------------------------------------------------------------------------------------ attaching
        internal int Attaches, Detaches;

        void OnAttached(AttachmentMount mount, int index)
        {
            Attaches++;
            // FVRFireArmAttachmentInterface.OnAttach: the attach sound (volume 0.2, pitch 1 to 1.1); LaserLightAttachment.OnAttach: UpdateParams
            PlayEvent(Def.attach, F45Lights.Doc?.pool, Def.attachOverride);
            F45Lights.AttachSounds++;
            UpdateParams();
        }

        void OnDetached(AttachmentMount mount, int index)
        {
            Detaches++;
            PlayEvent(Def.detach, F45Lights.Doc?.pool, Def.attachOverride);
            F45Lights.AttachSounds++;
        }
    }
}
