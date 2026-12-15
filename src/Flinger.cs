// F45-Redux: H3VR's clay thrower (FistVR.ThingFlinger), with its own control panel.
//   F45Flinger      ThingFlinger's rules, re-run as H3VR's code has them: the barrel swings to the chosen elevation at
//                   90 degrees a second; SCAN OBJECT takes the first physical object in the scanning bed (H3VR:
//                   Physics.OverlapBox(ScanningBed, localScale / 2), triggers included); START waits Random(5, 10) s,
//                   START NOW 0.1 s; a program is waves of targets 0.2 s apart, waves TimeBetweenWaves apart, for
//                   ProgramLength waves (Infinite: until STOP); each throw plays H3VR's fire sound after the speed-of-
//                   sound delay and spawns a fresh copy of the scanned object at the muzzle, turned by the spread
//                   (three random points in the unit circle summed, x spread, as pitch and yaw in degrees), with the
//                   launch velocity along its forward; every copy is destroyed after AutoDelete seconds (shards and
//                   all: H3VR's shards stay children of the object), CLEAR TARGETS destroys them at once.
//   F45PanelButton  H3VR's FVRPointableButton on H3VR2's UI: hovered and clicked by the game's own hand ray and poke
//                   (XRI's TrackedDeviceGraphicRaycaster on the canvas, as every H3VR2 world panel), H3VR's hover colors
//                   (lerp at 5 per second), H3VR's button calls (Button.onClick's persistent calls, from the cache).
//   F45ButtonSet    H3VR's OptionsPanel_ButtonSet (the selected value's button lit).
// The panel's layout, sprites, labels, fonts, colors, and every value table come from the player's H3VR install
// (tools/f45x/flinger.py); see notes/DESIGN.md, Revision 2.8.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Footlong;
using Footlong.Content;
using Footlong.Serialization;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using UnityEngine.XR.Interaction.Toolkit.UI;

namespace F45Redux
{
    /// <summary>marks a vault prop's body (and each thrown copy): which cache prop it is made from</summary>
    public class F45Prop : MonoBehaviour
    {
        public string Path, Id, DisplayName;
    }

    public class F45Flinger : MonoBehaviour
    {
        internal FlingerInfo Info;
        internal LevelBuilder B;
        internal Transform Barrel, Muzzle, ScanBed, PanelSound;
        internal Rigidbody RB;
        internal Canvas Canvas;
        internal readonly Dictionary<string, F45ButtonSet> Sets = new Dictionary<string, F45ButtonSet>();
        internal readonly List<F45PanelButton> Buttons = new List<F45PanelButton>();
        internal GameObject BtnStartNow, BtnStart, BtnStop, BtnClear, Settings;
        internal TMP_Text Label;
        internal Image PanelBacking;      // the panel's full-size backing: the only UI raycast target that is no button's

        // H3VR's state (ThingFlinger's private fields; the indices start from the vault element's flags)
        internal int ElevationIdx = 3, VelocityIdx = 3, SpreadIdx = 3, AutoDeleteIdx = 4, ProgramLengthIdx = 3, WaveSizeIdx, TimeBetweenIdx = 2;
        internal float MuzzleElevation;
        internal int WavesLeft, TargetsLeft;
        internal float TimeLeft;
        internal bool Running, Infinite, SwitchedOn = true, HasScanned;
        bool firedThisFrame;
        // what was scanned: one of this level's props (its cache path), or an H3VR2 item (its definition)
        internal string ScannedPath, ScannedName;
        internal ItemDef ScannedItem;

        internal sealed class Flung { public GameObject Root; public List<GameObject> Objects; public float Timer; public bool Item; public float Born; }
        internal readonly List<Flung> Spawned = new List<Flung>();
        internal const int SafetyCap = 128;       // H3VR has none; its settings allow at most about 100 at once (see DESIGN.md)
        internal int Fired, Thrown, Deleted, Cleared, Beeps, CapDeleted;
        internal string LastEvent = "";
        internal Vector3 LastLaunchVelocity;
        internal Quaternion LastLaunchRotation;
        internal GameObject LastThrown;
        internal static F45Flinger Current;

        float[] V(string k) => Info.values != null && Info.values.TryGetValue(k, out var a) ? a : new float[] { 0f };
        static float At(float[] a, int i) => a[Mathf.Clamp(i, 0, a.Length - 1)];
        internal float Elevation => At(V("LaunchElevation"), ElevationIdx);
        internal float Velocity => At(V("LaunchVelocity"), VelocityIdx);
        internal float Spread => At(V("LaunchSpread"), SpreadIdx);
        internal float AutoDelete => At(V("AutoDelete"), AutoDeleteIdx);
        internal float ProgramLength => At(V("ProgramLength"), ProgramLengthIdx);
        internal float WaveSize => At(V("WaveSize"), WaveSizeIdx);
        internal float TimeBetweenWaves => At(V("TimeBetweenWaves"), TimeBetweenIdx);

        internal void ConfigureFromFlags(Dictionary<string, string> f)
        {
            int I(string k, int d) => f != null && f.TryGetValue(k, out var s) && int.TryParse(s, out var v) ? v : d;
            ElevationIdx = I("m_launchElevationIndex", ElevationIdx);
            VelocityIdx = I("m_launchVelocityIndex", VelocityIdx);
            SpreadIdx = I("m_launchSpreadIndex", SpreadIdx);
            AutoDeleteIdx = I("m_autoDeleteIndex", AutoDeleteIdx);
            ProgramLengthIdx = I("m_programLengthIndex", ProgramLengthIdx);
            WaveSizeIdx = I("m_waveSizeIndex", WaveSizeIdx);
            TimeBetweenIdx = I("m_timeBetweenWavesIndex", TimeBetweenIdx);
            UpdateButtonDisplay();
            // H3VR: m_isSwitchedOn -> Invoke("DelayedInstantStart", 0.1f) -> BeginProgram(0.1f), which does nothing until an
            // object has been scanned (the default vault scene has none in the thrower: "CANNOT START PROGRAM")
            if (f != null && f.TryGetValue("m_isSwitchedOn", out var on) && bool.TryParse(on, out var b) && b)
                Invoke(nameof(DelayedInstantStart), 0.1f);
        }

        void DelayedInstantStart() => BeginProgram(0.1f);

        /// <summary>4.2: a Thing Flinger spawned from the Vendo (VendoFlinger.cs), not the level's own thrower</summary>
        internal bool FromVendo;

        void Start()
        {
            if (!FromVendo) Current = this;
            UpdateButtonDisplay();
        }

        void OnDestroy()
        {
            ClearTargets();
            if (Current == this) Current = null;
            if (FromVendo) VendoFlinger.Live.Remove(this);
        }

        // ---------------------------------------------------------------------------------------------- the panel
        /// <summary>a persistent call of an H3VR Button.onClick: the ThingFlinger's own methods</summary>
        internal void Call(string method, int arg)
        {
            LastEvent = method + "(" + arg + ")";
            switch (method)
            {
                case "Button_ScanObject": AttemptToScanObject(); break;
                case "Button_StartNow": Beep(0); BeginProgram(0.1f); break;
                case "Button_Start": Beep(0); BeginProgram(UnityEngine.Random.Range(5f, 10f)); break;
                case "Button_Stop": Beep(1); StopProgram(); break;
                case "Button_ClearTargets": Beep(1); ClearTargets(); break;
                case "Button_SetLaunchElevation": ElevationIdx = arg; Beep(0); break;
                case "Button_SetLaunchVelocity": VelocityIdx = arg; Beep(0); break;
                case "Button_SetLaunchSpread": SpreadIdx = arg; Beep(0); break;
                case "Button_SetAutoDelete": AutoDeleteIdx = arg; Beep(0); break;
                case "Button_SetProgramLength": ProgramLengthIdx = arg; Beep(0); break;
                case "Button_SetWaveSize": WaveSizeIdx = arg; Beep(0); break;
                case "Button_SetTimeBetweenWaves": TimeBetweenIdx = arg; Beep(0); break;
                default: Plugin.Log.LogWarning("[F45] clay thrower: unknown button call " + method); break;
            }
        }

        void Beep(int i)
        {
            Beeps++;
            if (Info.beeps == null || i >= Info.beeps.Count) return;
            PlayEvent(Info.beeps[i], Info.beepPool ?? "GenericClose", PanelSound != null ? PanelSound.position : transform.position, 0f);
        }

        internal static void PlayEvent(AudioEventInfo a, string pool, Vector3 pos, float delay)
        {
            if (a?.clips == null || a.clips.Length == 0 || F45Sfx.Clips == null) return;
            int id = a.clips[UnityEngine.Random.Range(0, a.clips.Length)];
            if (id < 0 || id >= F45Sfx.Clips.Length || F45Sfx.Clips[id] == null) return;
            F45Sfx.PlayPooled(pool, F45Sfx.Clips[id], pos, UnityEngine.Random.Range(a.volume[0], a.volume[1]), UnityEngine.Random.Range(a.pitch[0], a.pitch[1]), delay);
        }

        internal void UpdateButtonDisplay()
        {
            if (Label != null) Label.text = HasScanned && !string.IsNullOrEmpty(ScannedName) ? "Scanned Object: " + ScannedName : string.Empty;
            Set("OBS_LaunchElevation", ElevationIdx); Set("OBS_LaunchVelocity", VelocityIdx); Set("OBS_LaunchSpread", SpreadIdx);
            Set("OBS_AutoDelete", AutoDeleteIdx); Set("OBS_ProgramLength", ProgramLengthIdx); Set("OBS_WaveSize", WaveSizeIdx);
            Set("OBS_TimeBetweenWaves", TimeBetweenIdx);
            if (Settings != null && Settings.activeSelf == Running) Settings.SetActive(!Running);
            Show(BtnStart, HasScanned && !Running);
            Show(BtnStartNow, HasScanned && !Running);
            Show(BtnStop, HasScanned && Running);
        }

        void Set(string k, int i) { if (Sets.TryGetValue(k, out var s)) s.SetSelectedButton(i); }
        static void Show(GameObject g, bool on) { if (g != null && g.activeSelf != on) g.SetActive(on); }

        // ---------------------------------------------------------------------------------------------- H3VR's rules
        void Update()
        {
            firedThisFrame = false;
            float target = Elevation;
            float num = Mathf.MoveTowards(MuzzleElevation, target, Time.deltaTime * 90f);
            if (num != MuzzleElevation)
            {
                MuzzleElevation = num;
                if (Barrel != null) Barrel.localRotation = Quaternion.Euler(-MuzzleElevation, 0f, 0f);
            }
            TargetRoutine();
            CleanupRoutine();
        }

        internal void BeginProgram(float startTime)
        {
            if (!HasScanned) { Plugin.Verbose("clay thrower: CANNOT START PROGRAM (nothing scanned)"); return; }
            Running = true;
            Infinite = ProgramLengthIdx == 0;
            WavesLeft = Mathf.RoundToInt(ProgramLength - 1f);
            TargetsLeft = Mathf.RoundToInt(WaveSize);
            TimeLeft = startTime;
            UpdateButtonDisplay();
        }

        void StopProgram()
        {
            Running = false;
            SwitchedOn = false;
            UpdateButtonDisplay();
        }

        void TargetRoutine()
        {
            if (!Running) return;
            TimeLeft -= Time.deltaTime;
            if (TimeLeft < 0f)
            {
                if (TargetsLeft > 0)
                {
                    TimeLeft = 0.2f;
                    TargetsLeft--;
                    FireTarget();
                }
                else if (WavesLeft > 0 || Infinite)
                {
                    TimeLeft = TimeBetweenWaves;
                    WavesLeft--;
                    TargetsLeft = Mathf.RoundToInt(WaveSize);
                }
                else
                {
                    SwitchedOn = false;
                    Running = false;
                    UpdateButtonDisplay();
                }
            }
        }

        internal void FireTarget()
        {
            if (firedThisFrame || !HasScanned) return;
            firedThisFrame = true;
            Fired++;
            var head = Singleton<Player>.I != null && Singleton<Player>.I.Head != null ? Singleton<Player>.I.Head.position : transform.position;
            float delay = Vector3.Distance(head, transform.position) / 343f;
            PlayEvent(Info.fire, Info.firePool ?? "Generic", Muzzle.position, delay);
            // H3VR: the scanned object respawns at the muzzle (its vault offset is relative to itself: zero), turned to the
            // muzzle, then FirePhysicalObject turns it by the spread and sets its velocity along its forward
            var rot = Muzzle.rotation;
            Vector2 v = (UnityEngine.Random.insideUnitCircle + UnityEngine.Random.insideUnitCircle + UnityEngine.Random.insideUnitCircle) * Spread;
            rot = rot * Quaternion.Euler(v.x, v.y, 0f);
            var pos = Muzzle.position;
            float speed = Velocity;
            if (ScannedPath != null)
            {
                var root = B.SpawnPropCopy(ScannedPath, pos, rot, out var objs);
                if (root == null) { LastEvent = "throw failed: no copy of " + ScannedPath; return; }
                var rb = root.GetComponent<Rigidbody>();
                if (rb != null) { rb.isKinematic = false; rb.linearVelocity = root.transform.forward * speed; rb.angularVelocity = Vector3.zero; }
                Add(new Flung { Root = root, Objects = objs, Timer = AutoDelete, Born = Time.time });
                LastLaunchVelocity = root.transform.forward * speed; LastLaunchRotation = rot; LastThrown = root;
            }
            else if (ScannedItem != null) ThrowItem(ScannedItem, pos, rot, speed, AutoDelete);
        }

        /// <summary>an H3VR2 item: spawned as the Vendo's Spawnr does (asynchronously, as H3VR's vault spawn was)</summary>
        async void ThrowItem(ItemDef def, Vector3 pos, Quaternion rot, float speed, float life)
        {
            GameObject go = null;
            try { go = await Items.SpawnItemAsync(def, pos, rot); }
            catch (Exception e) { LastEvent = "item throw failed: " + e.Message; }
            if (go == null) return;
            if (this == null) { Destroy(go); return; }        // the level went while it loaded
            go.transform.SetPositionAndRotation(pos, rot);
            var objs = new List<GameObject> { go };
            var crb = go.GetComponent<CompoundRigidbody>();
            if (crb != null) foreach (var c in crb.childBodies) if (c != null) objs.Add(c.gameObject);
            foreach (var o in objs)
                foreach (var rb in o.GetComponentsInChildren<Rigidbody>())
                { rb.isKinematic = false; rb.linearVelocity = rot * Vector3.forward * speed; }
            Add(new Flung { Root = go, Objects = objs, Timer = life, Item = true, Born = Time.time });
            LastLaunchVelocity = rot * Vector3.forward * speed; LastLaunchRotation = rot; LastThrown = go;
        }

        void Add(Flung f)
        {
            Thrown++;
            if (Spawned.Count >= SafetyCap) { Kill(Spawned[0]); Spawned.RemoveAt(0); CapDeleted++; }
            Spawned.Add(f);
        }

        static void Kill(Flung f)
        {
            if (f?.Objects == null) return;
            foreach (var o in f.Objects)
            {
                if (o == null) continue;
                var inter = o.GetComponent<Interactable>();
                try { if (inter != null && inter.IsBeingHeld) inter.ForceDrop(); } catch (Exception) { }
                Destroy(o);
            }
        }

        void CleanupRoutine()
        {
            for (int i = Spawned.Count - 1; i >= 0; i--)
            {
                Spawned[i].Timer -= Time.deltaTime;
                if (Spawned[i].Timer < 0f)
                {
                    Kill(Spawned[i]);
                    Spawned.RemoveAt(i);
                    Deleted++;
                }
            }
        }

        internal void ClearTargets()
        {
            foreach (var f in Spawned) { Kill(f); Cleared++; }
            Spawned.Clear();
        }

        /// <summary>H3VR's AttemptToScanObject: the first collider in the scanning bed whose attached rigidbody is a
        /// physical object other than the thrower itself</summary>
        internal void AttemptToScanObject()
        {
            Physics.SyncTransforms();
            var cols = Physics.OverlapBox(ScanBed.position, Env.V3(Info.scan.halfExtents), ScanBed.rotation, ~0, QueryTriggerInteraction.Collide);
            foreach (var c in cols)
            {
                var rb = c.attachedRigidbody;
                if (rb == null || rb == RB) continue;
                if (rb.GetComponent<F45Flinger>() != null) continue;      // 4.2: another thrower is never scanned (it was a prop, then skipped)
                var prop = rb.GetComponent<F45Prop>();
                if (prop != null && prop.GetComponent<F45Flinger>() == null)
                {
                    var g = rb.GetComponent<F45Grabbable>();
                    bool held = g != null && g.Interactable != null && g.Interactable.IsBeingHeld;
                    // H3VR: a held object scans as nothing (ScanObjectToVaultFile refuses it) but the thrower counts as loaded
                    ScannedPath = held ? null : prop.Path; ScannedItem = null; ScannedName = held ? null : prop.DisplayName;
                    HasScanned = true; Beep(0); UpdateButtonDisplay();
                    LastEvent = "scanned " + (held ? "a held object (nothing)" : prop.DisplayName);
                    return;
                }
                var sor = rb.GetComponent<SerializableObjectRoot>() ?? rb.GetComponentInParent<SerializableObjectRoot>();
                if (sor != null && sor.ItemDef.TryGetAsset(out ItemDef def) && def != null)
                {
                    var inter = sor.GetComponent<Interactable>();
                    bool held = inter != null && inter.IsBeingHeld;
                    ScannedPath = null; ScannedItem = held ? null : def; ScannedName = held ? null : def.name;
                    HasScanned = true; Beep(0); UpdateButtonDisplay();
                    LastEvent = "scanned " + (held ? "a held item (nothing)" : "item " + def.name);
                    return;
                }
            }
            HasScanned = false;
            UpdateButtonDisplay();
            Beep(1);
            LastEvent = "scan found nothing (" + cols.Length + " colliders in the bed)";
        }
    }

    /// <summary>H3VR's OptionsPanel_ButtonSet with UsesPointableButtons</summary>
    internal sealed class F45ButtonSet
    {
        internal Color Selected, Unselected, Highlighted;
        internal readonly List<F45PanelButton> Buttons = new List<F45PanelButton>();
        internal int SelectedButton;

        internal void SetSelectedButton(int index) { SelectedButton = index; UpdateButtonVisual(); }

        internal void UpdateButtonVisual()
        {
            foreach (var b in Buttons) { if (b == null) continue; b.ColorUnselected = Unselected; b.ColorSelected = Highlighted; }
            if (SelectedButton >= 0 && SelectedButton < Buttons.Count && Buttons[SelectedButton] != null)
            { Buttons[SelectedButton].ColorUnselected = Selected; Buttons[SelectedButton].ColorSelected = Highlighted; }
            foreach (var b in Buttons) if (b != null) b.ForceUpdate();
        }
    }

    /// <summary>H3VR's FVRPointableButton, driven by H3VR2's UI pointer events (the hand ray and the poke)</summary>
    public class F45PanelButton : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler, IPointerDownHandler, IPointerUpHandler, IPointerClickHandler
    {
        public Color ColorUnselected, ColorSelected;
        public Image Image;
        public Graphic Text;
        internal List<(string method, int arg, F45ButtonSet set)> Calls = new List<(string, int, F45ButtonSet)>();
        internal F45Flinger Flinger;
        float scaleTick;
        readonly HashSet<int> pointers = new HashSet<int>();
        internal static int Clicks, Hovers;
        internal static string LastClick;
        internal static FMODUnity.EventReference HoverSound;
        internal static bool HasHoverSound;

        void Awake()
        {
            if (Image != null) Image.color = ColorUnselected;
            if (Text != null) Text.color = ColorUnselected;
        }

        internal void ForceUpdate()
        {
            if (Image != null) Image.color = Color.Lerp(ColorUnselected, ColorSelected, scaleTick);
            if (Text != null) Text.color = Color.Lerp(ColorUnselected, ColorSelected, scaleTick);
        }

        void OnDisable() { pointers.Clear(); }

        void Update()
        {
            bool pointed = pointers.Count > 0;
            float next = Mathf.Clamp01(scaleTick + (pointed ? 5f : -5f) * Time.deltaTime);
            if (pointed ? next > scaleTick : next < scaleTick) { scaleTick = next; ForceUpdate(); }
        }

        public void OnPointerEnter(PointerEventData e)
        {
            bool first = pointers.Count == 0;
            pointers.Add(e.pointerId);
            if (!first) return;
            Hovers++;
            // H3VR2's own hover feedback: its UI buttons' FMOD hover sound (ReactiveButton) and a haptic tick (VolumetricUI: 0.3)
            try
            {
                if (HasHoverSound && Singleton<global::Audio>.I != null) Singleton<global::Audio>.I.PlaySound(HoverSound, transform.position);
                var hand = HandOf(e);
                if (hand != Player.Handedness.None && Singleton<Haptic>.I != null) Singleton<Haptic>.I.PlayHaptic(0.3f, 0f, hand);
            }
            catch (Exception) { }
        }

        public void OnPointerExit(PointerEventData e) { pointers.Remove(e.pointerId); }

        // the press target is this button (the input module clicks the object that took the press)
        public void OnPointerDown(PointerEventData e) { }
        public void OnPointerUp(PointerEventData e) { }

        public void OnPointerClick(PointerEventData e)
        {
            if (Pause.IsPaused) return;
            Clicks++;
            LastClick = name;
            foreach (var (method, arg, set) in Calls)
            {
                if (set != null) set.SetSelectedButton(arg);
                else if (Flinger != null) Flinger.Call(method, arg);
            }
        }

        static Player.Handedness HandOf(PointerEventData e)
        {
            var p = Singleton<Player>.I;
            if (p == null || !(e is TrackedDeviceEventData td) || !(td.interactor is Component c) || c == null) return Player.Handedness.None;
            var pos = c.transform.position;
            float l = p.LeftHand != null ? Vector3.Distance(pos, p.LeftHand.position) : float.MaxValue;
            float r = p.RightHand != null ? Vector3.Distance(pos, p.RightHand.position) : float.MaxValue;
            return l <= r ? Player.Handedness.Left : Player.Handedness.Right;
        }
    }

    public partial class LevelBuilder
    {
        internal F45Flinger Flinger;
        internal string FlingerNotes = "";
        Transform thrownRoot;

        internal Transform ThrownRoot
        {
            get
            {
                if (thrownRoot == null) { thrownRoot = new GameObject("Thrown").transform; thrownRoot.SetParent(transform, false); }
                return thrownRoot;
            }
        }

        /// <summary>a fresh copy of one of this level's props (its root body and shard bodies, as the level builds them),
        /// at a pose; kinematic locks off (H3VR's ThingFlinger). Null when the prop is not in this level. 4.2: the Thing
        /// Flinger from the Vendo is made the same way, under its own parent and with its locks as H3VR has them.</summary>
        internal GameObject SpawnPropCopy(string rootPath, Vector3 pos, Quaternion rot, out List<GameObject> objects, Transform parent = null, bool unlocked = true)
        {
            objects = new List<GameObject>();
            var s = SpawnPropSet(rootPath, pos, rot, parent, unlocked, objects);
            return s != null && s.Transforms.TryGetValue(rootPath, out var t) && t != null ? t.gameObject : null;
        }

        BodySet SpawnPropSet(string rootPath, Vector3 pos, Quaternion rot, Transform parent, bool unlocked, List<GameObject> objects)
        {
            var data = Plugin.Scene;
            var list = data.bodies.Where(b => (b.mask & Mask) != 0 && b.path != null && (b.path == rootPath || b.path.StartsWith(rootPath + "/", StringComparison.Ordinal))).ToList();
            var root = list.FirstOrDefault(b => b.path == rootPath);
            if (root == null) return null;
            var r0p = Env.V3(root.pos); var r0q = Env.Q(root.rot);
            var delta = rot * Quaternion.Inverse(r0q);
            var s = new BodySet { Unlocked = unlocked };
            BuildSet(s, list, b => (pos + delta * (Env.V3(b.pos) - r0p), delta * Env.Q(b.rot)), parent != null ? parent : ThrownRoot, null);
            foreach (var kv in s.Transforms) if (kv.Value != null) objects?.Add(kv.Value.gameObject);
            return s.Transforms.ContainsKey(rootPath) ? s : null;
        }

        /// <summary>the clay thrower: barrel pivot, muzzle, scanning bed, its panel, and H3VR's state from the vault flags</summary>
        void BuildFlinger(SceneData data)
        {
            var info = data.breakables?.flinger;
            if (info == null) { FlingerNotes = "no clay thrower data in the cache"; return; }
            var prop = data.props?.FirstOrDefault(p => p.id == "ThingFlinger" && (p.mask & Mask) != 0);
            if (prop == null || !bodyTransforms.TryGetValue(prop.path, out var body)) { FlingerNotes = "no clay thrower in this level"; return; }
            var f = AttachFlinger(body, bodies.TryGetValue(prop.path, out var rb) ? rb : null, prop.path, NodeObjects, info, false, out int moved);
            f.ConfigureFromFlags(prop.flags);
            Flinger = f;
            FlingerNotes = $"barrel parts moved to the pivot: {moved}; panel: {FlingerPanel.Notes}";
            Plugin.Log.LogInfo("[F45] clay thrower: " + FlingerNotes);
        }

        /// <summary>H3VR's ThingFlinger on a built thrower body (the level's, or 4.2's from the Vendo): barrel pivot, muzzle,
        /// scanning bed, panel sound point, and the panel</summary>
        F45Flinger AttachFlinger(Transform body, Rigidbody rb, string path, Dictionary<string, List<(string node, GameObject go, Collider col)>> nodes, FlingerInfo info, bool fromVendo, out int moved)
        {
            var f = body.gameObject.AddComponent<F45Flinger>();
            f.Info = info; f.B = this; f.FromVendo = fromVendo;
            f.RB = rb;
            // the barrel: its renderer and collider (built in the body's space) go under a pivot at H3VR's barrel transform
            var pivot = LevelBuilder.PoseChild(body, "F45 barrel", info.barrel.pose);
            moved = 0;
            if (nodes.TryGetValue(path, out var objs))
                foreach (var (node, go, col) in objs)
                    if (go != null && Under(node, info.barrel.node)) { go.transform.SetParent(pivot, true); moved++; }
            f.Barrel = pivot;
            f.Muzzle = LevelBuilder.PoseChild(pivot, "F45 muzzle", info.muzzle.pose);
            f.ScanBed = LevelBuilder.PoseChild(body, "F45 scanning bed", info.scan.pose);
            f.PanelSound = LevelBuilder.PoseChild(body, "F45 panel sound", info.panelSound.pose);
            try { FlingerPanel.Build(this, f, body, info); }
            catch (Exception e) { Plugin.Log.LogError("[F45] clay thrower panel: " + e); Stats.Errors++; }
            return f;
        }

        /// <summary>4.2: the panel's fonts, made once per level (or kit) and shared by every thrower in it</summary>
        internal TMP_FontAsset[] PanelFonts;
    }

    /// <summary>H3VR's panel rebuilt as an H3VR2 world-space UI: Canvas + GraphicRaycaster + XRI's
    /// TrackedDeviceGraphicRaycaster (what the game's hand ray and poke use) + UiInteractorsVisibility (which shows the
    /// game's UI ray and poke near it), on the game's own UI layer</summary>
    internal static class FlingerPanel
    {
        internal static string Notes = "";
        internal static string FontNote = "";

        internal static void Build(LevelBuilder b, F45Flinger f, Transform body, FlingerInfo info)
        {
            var notes = new List<string>();
            int uiLayer = 5;
            var other = UnityEngine.Object.FindObjectsByType<TrackedDeviceGraphicRaycaster>(FindObjectsInactive.Include, FindObjectsSortMode.None).FirstOrDefault(r => r != null);
            if (other != null) uiLayer = other.gameObject.layer;
            notes.Add($"UI layer {uiLayer} ({LayerMask.LayerToName(uiLayer)}, from {(other != null ? other.name : "default")})");
            // H3VR2's hover sound: the FMOD event its ReactiveButtons play
            F45PanelButton.HasHoverSound = false;
            try
            {
                var fi = typeof(Footlong.SharedUI.ReactiveButton).GetField("_hoverEvent", BindingFlags.Instance | BindingFlags.NonPublic);
                foreach (var rbt in Resources.FindObjectsOfTypeAll<Footlong.SharedUI.ReactiveButton>())
                {
                    if (rbt == null || fi == null) continue;
                    var ev = (FMODUnity.EventReference)fi.GetValue(rbt);
                    if (!ev.IsNull) { F45PanelButton.HoverSound = ev; F45PanelButton.HasHoverSound = true; notes.Add("hover sound from " + rbt.name); break; }
                }
            }
            catch (Exception e) { notes.Add("no hover sound (" + e.Message + ")"); }
            if (b.PanelFonts == null) b.PanelFonts = Fonts(b, info, notes);
            var fonts = b.PanelFonts;
            // sprites
            var sprites = new Sprite[info.sprites?.Count ?? 0];
            for (int i = 0; i < sprites.Length; i++)
            {
                var s = info.sprites[i];
                var tex = b.TextureAt(s.texture);
                if (tex == null) continue;
                tex.wrapMode = TextureWrapMode.Clamp;
                var bd = s.border ?? new float[4];
                sprites[i] = b.TrackObject(Sprite.Create(tex, new Rect(s.rect[0], s.rect[1], s.rect[2], s.rect[3]), new Vector2(s.pivot[0], s.pivot[1]), s.ppu, 0,
                                                         SpriteMeshType.FullRect, new Vector4(bd[0], bd[1], bd[2], bd[3])));
                sprites[i].name = "F45 " + s.name;
            }
            // the canvas
            var cgo = new GameObject("F45 thrower panel", typeof(RectTransform));
            cgo.layer = uiLayer;
            var crt = (RectTransform)cgo.transform;
            crt.SetParent(body, false);
            var canvas = cgo.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.WorldSpace;      // first: a screen-space canvas drives its own rect and scale
            canvas.worldCamera = b.HeadCamera;
            var cp = info.canvas.pose;
            crt.localPosition = new Vector3(cp[0], cp[1], cp[2]);
            crt.localRotation = new Quaternion(cp[3], cp[4], cp[5], cp[6]);
            crt.localScale = Env.V3(info.canvas.scale);
            crt.sizeDelta = Env.V2(info.canvas.size);
            crt.pivot = Env.V2(info.canvas.pivot);
            var scaler = cgo.AddComponent<CanvasScaler>();
            scaler.referencePixelsPerUnit = info.canvas.referencePixelsPerUnit;
            scaler.dynamicPixelsPerUnit = info.canvas.dynamicPixelsPerUnit;
            var gr = cgo.AddComponent<GraphicRaycaster>();
            gr.ignoreReversedGraphics = true;
            var tdr = cgo.AddComponent<TrackedDeviceGraphicRaycaster>();
            tdr.ignoreReversedGraphics = true;
            var vis = cgo.AddComponent<UiInteractorsVisibility>();
            vis.farInteractor = true; vis.nearInteractor = true;
            f.Canvas = canvas;
            // H3VR's objects in order (parents first); node 0 is the canvas itself
            var gos = new GameObject[info.nodes.Count];
            gos[0] = cgo;
            var images = new Image[gos.Length];
            var texts = new TMP_Text[gos.Length];
            for (int i = 1; i < gos.Length; i++)
            {
                var n = info.nodes[i];
                var go = new GameObject(n.name, typeof(RectTransform));
                go.layer = uiLayer;
                var rt = (RectTransform)go.transform;
                rt.SetParent(gos[Mathf.Max(0, n.parent)].transform, false);
                rt.anchorMin = Env.V2(n.anchorMin); rt.anchorMax = Env.V2(n.anchorMax); rt.pivot = Env.V2(n.pivot);
                rt.sizeDelta = Env.V2(n.sizeDelta);
                rt.anchoredPosition3D = new Vector3(n.anchoredPosition[0], n.anchoredPosition[1], n.z);
                rt.localRotation = Env.Q(n.rot); rt.localScale = Env.V3(n.scale);
                gos[i] = go;
                if (n.image != null)
                {
                    var im = go.AddComponent<Image>();
                    if (n.image.sprite >= 0 && n.image.sprite < sprites.Length) im.sprite = sprites[n.image.sprite];
                    im.type = n.image.type == 1 ? Image.Type.Sliced : Image.Type.Simple;
                    im.color = Env.Col(n.image.color);
                    im.raycastTarget = n.image.raycast;
                    im.preserveAspect = n.image.preserveAspect;
                    im.fillCenter = n.image.fillCenter;
                    im.enabled = n.image.enabled;
                    images[i] = im;
                }
                else if (n.text != null)
                {
                    var t = go.AddComponent<TextMeshProUGUI>();
                    var fa = n.text.font >= 0 && n.text.font < fonts.Length ? fonts[n.text.font] : null;
                    if (fa != null) t.font = fa;
                    t.fontSize = n.text.size;
                    t.fontStyle = (n.text.style & 1) != 0 ? FontStyles.Bold : FontStyles.Normal;
                    if ((n.text.style & 2) != 0) t.fontStyle |= FontStyles.Italic;
                    t.alignment = Align(n.text.align);
                    t.textWrappingMode = n.text.hOverflow == 0 ? TextWrappingModes.Normal : TextWrappingModes.NoWrap;
                    t.overflowMode = TextOverflowModes.Overflow;
                    t.richText = n.text.richText;
                    t.color = Env.Col(n.text.color);
                    t.raycastTarget = n.text.raycast;
                    t.text = n.text.text ?? "";
                    t.enabled = n.text.enabled;
                    texts[i] = t;
                }
            }
            // buttons and button sets (references resolved after every object exists)
            var setOf = new Dictionary<int, F45ButtonSet>();
            for (int i = 0; i < gos.Length; i++)
            {
                var s = info.nodes[i].set;
                if (s == null) continue;
                setOf[i] = new F45ButtonSet { Selected = Env.Col(s.selectedColor), Unselected = Env.Col(s.unselectedColor), Highlighted = Env.Col(s.highlightedColor), SelectedButton = s.selected };
            }
            var buttonOf = new Dictionary<int, F45PanelButton>();
            for (int i = 1; i < gos.Length; i++)
            {
                var n = info.nodes[i];
                if (n.button == null) continue;
                var pb = gos[i].AddComponent<F45PanelButton>();
                pb.Flinger = f;
                if (n.pointable != null)
                {
                    pb.ColorUnselected = Env.Col(n.pointable.unselected); pb.ColorSelected = Env.Col(n.pointable.selected);
                    if (n.pointable.image >= 0) pb.Image = images[n.pointable.image];
                    if (n.pointable.text >= 0) pb.Text = texts[n.pointable.text];
                    pb.ForceUpdate();
                }
                foreach (var c in n.button.calls ?? new List<FlingerCall>())
                {
                    if (c.target is string ts && ts == "flinger") pb.Calls.Add((c.method, c.arg, null));
                    else
                    {
                        int ti = Convert.ToInt32(c.target);
                        if (setOf.TryGetValue(ti, out var set)) pb.Calls.Add((c.method, c.arg, set));
                    }
                }
                buttonOf[i] = pb;
                f.Buttons.Add(pb);
            }
            foreach (var kv in setOf)
            {
                foreach (var bi in info.nodes[kv.Key].set.buttons ?? new int[0])
                    kv.Value.Buttons.Add(buttonOf.TryGetValue(bi, out var pb) ? pb : null);
                kv.Value.UpdateButtonVisual();
            }
            int F(string k) => info.fields != null && info.fields.TryGetValue(k, out var v) ? v : -1;
            foreach (var k in new[] { "OBS_LaunchElevation", "OBS_LaunchVelocity", "OBS_LaunchSpread", "OBS_AutoDelete", "OBS_ProgramLength", "OBS_WaveSize", "OBS_TimeBetweenWaves" })
                if (setOf.TryGetValue(F(k), out var set)) f.Sets[k] = set;
            // UI raycast targets. H3VR's pointer hit FVRPointable colliders, never UI raycasts, so H3VR's raycastTarget flags
            // (on every row image, label, and the title) meant nothing there; under H3VR2's UI ray every one of them is a
            // graphic with no click handler that can take a click meant for a button (a button shown this frame is not
            // raycast until the canvas has drawn it: XRI skips depth -1). Only a button's own graphics and the panel's
            // full-size backing (so the ray rests on the panel, under everything) stay targets.
            int keptButton = 0, keptBacking = 0, cleared = 0;
            var csize = Env.V2(info.canvas.size);
            for (int i = 1; i < gos.Length; i++)
            {
                Graphic g = (Graphic)images[i] ?? texts[i];
                if (g == null || !g.raycastTarget) continue;
                bool ownedByButton = false;
                for (var t = gos[i].transform; t != null && t != crt; t = t.parent) if (t.GetComponent<F45PanelButton>() != null) { ownedByButton = true; break; }
                var n = info.nodes[i];
                bool panelBacking = n.parent == 0 && images[i] != null && n.sizeDelta != null && n.sizeDelta[0] >= csize.x * 0.9f && n.sizeDelta[1] >= csize.y * 0.9f;
                if (ownedByButton) keptButton++;
                else if (panelBacking) { keptBacking++; f.PanelBacking = images[i]; }
                else { g.raycastTarget = false; cleared++; }
            }
            notes.Add($"UI raycast targets: {keptButton} button graphics, {keptBacking} panel backing; {cleared} row, label, and title graphics without a handler made non-targets");
            GameObject G(string k) { int i = F(k); return i >= 0 && i < gos.Length ? gos[i] : null; }
            f.BtnStartNow = G("BTN_StartNow"); f.BtnStart = G("BTN_Start"); f.BtnStop = G("BTN_Stop"); f.BtnClear = G("BTN_ClearTargets");
            f.Settings = G("Settings");
            int li = F("LBL_ScannedObject");
            f.Label = li >= 0 && li < texts.Length ? texts[li] : null;
            // H3VR's inactive objects last (so every component was set up first)
            for (int i = 1; i < gos.Length; i++) if (!info.nodes[i].active) gos[i].SetActive(false);
            notes.Add($"{gos.Length} objects, {f.Buttons.Count} buttons, {setOf.Count} button sets, {sprites.Count(s => s != null)} sprites, fonts: {FontNote}");
            Notes = string.Join("; ", notes);
        }

        static TextAlignmentOptions Align(int a)
        {
            switch (a)
            {
                case 0: return TextAlignmentOptions.TopLeft;
                case 1: return TextAlignmentOptions.Top;
                case 2: return TextAlignmentOptions.TopRight;
                case 3: return TextAlignmentOptions.Left;
                case 5: return TextAlignmentOptions.Right;
                case 6: return TextAlignmentOptions.BottomLeft;
                case 7: return TextAlignmentOptions.Bottom;
                case 8: return TextAlignmentOptions.BottomRight;
                default: return TextAlignmentOptions.Center;
            }
        }

        /// <summary>H3VR's own fonts (Roboto Slab, from the cache) as TextMeshPro dynamic font assets; the game's own UI
        /// font when that is not possible (logged)</summary>
        static TMP_FontAsset[] Fonts(LevelBuilder b, FlingerInfo info, List<string> notes)
        {
            var list = info.fonts ?? new List<FlingerFont>();
            var outp = new TMP_FontAsset[list.Count];
            TMP_FontAsset game = null;
            try
            {
                var gt = UnityEngine.Object.FindObjectsByType<TextMeshProUGUI>(FindObjectsInactive.Include, FindObjectsSortMode.None)
                    .FirstOrDefault(t => t != null && t.font != null && t.font.material != null && t.font.material.shader != null && t.font.material.shader.isSupported);
                game = gt != null ? gt.font : TMP_Settings.defaultFontAsset;
            }
            catch (Exception) { }
            var used = new List<string>();
            // TMP makes a font asset's material with "TextMeshPro/Mobile/Distance Field"; if the game did not ship that shader,
            // the game's own SDF shader (the one its UI text renders with) is used for ours
            try
            {
                if (Shader.Find("TextMeshPro/Mobile/Distance Field") == null && game != null && game.material != null)
                {
                    var fi = typeof(ShaderUtilities).GetField("k_ShaderRef_MobileSDF", BindingFlags.Static | BindingFlags.NonPublic);
                    if (fi != null && fi.GetValue(null) == null) { fi.SetValue(null, game.material.shader); used.Add("SDF shader " + game.material.shader.name + " (the game's)"); }
                }
            }
            catch (Exception e) { used.Add("shader setup: " + e.Message); }
            for (int i = 0; i < list.Count; i++)
            {
                TMP_FontAsset fa = null;
                try
                {
                    var path = System.IO.Path.Combine(Plugin.CacheDir, list[i].file);
                    fa = TMP_FontAsset.CreateFontAsset(path, 0, 90, 9, UnityEngine.TextCore.LowLevel.GlyphRenderMode.SDFAA, 1024, 1024);
                    if (fa != null)
                    {
                        fa.name = "F45 " + list[i].name;
                        b.TrackObject(fa);
                        if (fa.material != null) b.TrackObject(fa.material);
                        if (fa.atlasTextures != null) foreach (var t in fa.atlasTextures) if (t != null) b.TrackObject(t);
                        if (game != null) fa.fallbackFontAssetTable = new List<TMP_FontAsset> { game };
                        used.Add(list[i].name + " (H3VR's, shader " + (fa.material != null && fa.material.shader != null ? fa.material.shader.name : "none") + ")");
                    }
                }
                catch (Exception e) { used.Add(list[i].name + " failed: " + e.GetType().Name + " " + e.Message); fa = null; }
                if (fa == null) { fa = game; used.Add(list[i].name + " -> the game's " + (game != null ? game.name : "none")); }
                outp[i] = fa;
            }
            FontNote = string.Join(", ", used);
            return outp;
        }
    }
}
