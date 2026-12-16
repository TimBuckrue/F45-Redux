// 4.3: hand pose files. A JSON file in <BepInEx>\config\F45Redux\poses replaces one of the mod's hand poses, both
// hands (the format is in HandPoseFile.cs). ClayPotSmall_Body.json and ClayPotLarge_Body.json replace the pots' body
// grip pose (PotBodyGrip). Without a file, the computed pose is used.
// 4.3: the mod's own default poses are built in: poses\<name>.json in the repository, embedded in the DLL as resources
// poses/<name>.json (tools\build.py checks them and embeds every file there). For each name the pose used is a file in
// the config folder if there is a good one, else the built-in pose, else the computed pose (pots' bodies) or the
// borrowed one (the other groups). A built-in pose goes the same way as a file: parsed by HandPoseFile.TryParse with the
// group's mirror axis and copied into the same pose asset, so it acts exactly as that file in the config folder would.
// Every other group of grab points takes a file too, named by the prop and the group: <PropId>_Rim.json (a pot's rim
// grips), <PropId>_Grip.json (the other props' grips, both faces of the steel plate), and <light id>_Grip.json (the
// flashlights). These groups borrow a pose of one of the game's items, which other items share and which is never
// changed: with a file, the group's grab points get a pose asset of their own, filled from the file, and the borrowed
// pose comes back when the file goes. A file's hold means the same on every grab point of its group (the copies around
// a prop are the first one turned about the prop's axis, the plate's back face the front one turned over). A file with
// one hand gets the other mirrored across the plane the borrowed pose's own two hands use (MirrorAxis: for the pots'
// rims the pot's radial plane, the grab point's local x-y plane, not the game's default y-z plane). A file is read when its pose is built and again
// when it changes, removed, or added: its write time is checked 4 times a second while one of the mod's levels is up.
// The pose changes in place, so a hand holding the pot shows it on the next frame. A bad file is ignored with one log
// line, and the pose stays as it was. The glove fit keeps placing the grab points from the computed pose, so a file's
// hold is relative to the grab points as the fit leaves them. -f45-dump-poses writes, for every pose name when its
// first grab point is made, the pose used when there is no file (the built-in pose, else the computed or borrowed one)
// into the folder's "builtin" subfolder (both builds). Those files are not read: copy one up a folder to change it.
// Folder, FileFor, Subjects, and Counterpart are public so that any other plugin can find which grab point reads which
// file, which objects have grab points, and which grab point the other hand uses, without a reference to this plugin.
// Builds, Build, and Release build one of this mod's objects for another plugin that asks, for example to look at its
// grab points: the flashlights, which have no prefab (the Vendo's spawn is answered by building them, VendoLights.cs).
// The object is inert and inactive (never drawn), in no list of the mod's or the game's, and destroyed with the level
// or when it is handed back.
// The body grab points come in pairs: "F45 grip side R k" for the right hand and "F45 grip side L k" for the left, the
// same copy k. Each pair is a mirror image across the pot's radial plane through copy k (positions within 0.05 mm,
// the same rotation), and all 16 copies share one frame convention (copy k is copy 0 turned about the pot's axis). So a
// file's hold means the same on all 16 points of a hand, and the left hand is the right one by the game's own mirror
// rule (position x negated, rotation y and z negated): a file with one hand needs no conversion.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using BepInEx;
using Footlong;
using HandPoseFiles;
using UnityEngine;

namespace F45Redux
{
    public static class PoseFiles
    {
        /// <summary>a name for lists</summary>
        public static string Label => "F45-Redux";

        /// <summary>the folder the pose files are read from</summary>
        public static string Folder => Path.Combine(Paths.ConfigPath, "F45Redux", "poses");

        /// <summary>the file name read for a grab point of one of the mod's props, or null when none is read for it</summary>
        public static string FileFor(GrabPoint gp)
        {
            if (gp == null) return null;
            if (groupOf.TryGetValue(gp, out var name)) return name + ".json";
            if (!PotBodyGrip.Parse(gp.name, out _, out _)) return null;
            var g = gp.GetComponentInParent<F45Grabbable>();
            return g != null && g.PropId != null ? g.PropId + "_Body.json" : null;
        }

        /// <summary>the local axis of a grab point that is the normal of the prop's mirror plane through it (0 x, the game's
        /// rule; 1 y; 2 z): how the other hand follows from one</summary>
        public static int MirrorAxis(GrabPoint gp)
        {
            if (gp != null && groupOf.TryGetValue(gp, out var name) && groups.TryGetValue(name, out var grp)) return grp.Axis;
            return 0;     // the body grips: each hand on its own point, the two points mirror images (the game's rule)
        }

        /// <summary>one prop of each kind with grab points, in the level that is up now</summary>
        public static IEnumerable<GameObject> Subjects()
        {
            var seen = new HashSet<string>();
            foreach (var g in UnityEngine.Object.FindObjectsByType<F45Grabbable>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
                if (g != null && g.PropId != null && g.GripPoints.Count > 0 && seen.Add(g.PropId)) yield return g.gameObject;
            foreach (var l in F45Lights.Live)
                if (l != null && l.Def != null && l.Grips.Count > 0 && seen.Add(l.Def.id)) yield return l.gameObject;
        }

        /// <summary>for a body grab point of one hand, the same copy's point of the other hand (R k and L k); null otherwise</summary>
        public static GrabPoint Counterpart(GrabPoint gp)
        {
            if (gp == null || !PotBodyGrip.Parse(gp.name, out var h, out var k)) return null;
            var g = gp.GetComponentInParent<F45Grabbable>();
            if (g == null) return null;
            var want = PotBodyGrip.Name(1 - h, k);
            return g.GripPoints.FirstOrDefault(x => x != null && x.name == want);
        }

        static readonly HashSet<GameObject> built = new HashSet<GameObject>();

        /// <summary>the flashlight with that item reference id (extref://friendly45.retubed/Item/Light_ItemID), or null</summary>
        static LightDef LightFor(string id)
        {
            if (string.IsNullOrEmpty(id) || !id.StartsWith(VendoLights.RefPrefix, StringComparison.Ordinal) || F45Lights.Doc?.lights == null) return null;
            var lid = id.Substring(VendoLights.RefPrefix.Length);
            return F45Lights.Doc.lights.FirstOrDefault(l => l != null && l.id == lid);
        }

        /// <summary>whether this mod builds the item with that reference id itself (it has no prefab): the flashlights</summary>
        public static bool Builds(string id) => LightFor(id) != null;

        /// <summary>one of this mod's objects built for another plugin that asks, for example to look at its grab points, in
        /// the level that is up: switched off, inactive (no physics, not drawn), built under the level, in no list of the
        /// Vendo's, the save's, or the mod's, and destroyed with the level or by Release. Its grab point has the pose a held
        /// one has (the pose file's, else the borrowed laser pose). Null while the flashlights' parts load (off the main
        /// thread, as for a spawn): ask again. An exception says why it cannot be built.</summary>
        public static GameObject Build(string id)
        {
            var d = LightFor(id);
            if (d == null) throw new ArgumentException("this mod does not build " + id);
            built.RemoveWhere(x => x == null);
            var k = F45LightKit.Ensure(false);
            if (k == null) throw new InvalidOperationException(F45Lights.DocError ?? "no level is up");
            if (k.Failed) throw new InvalidOperationException("the flashlights' parts could not be loaded (" + k.Error + ")");
            if (!k.Ready || !k.PoseDone) return null;
            if (k.PoseSource == null) throw new InvalidOperationException("the flashlight has no grab point in this level, because " + k.PoseState);
            var l = k.Build(d, new Vector3(0f, -6000f, 0f), Quaternion.identity, false);
            var go = l.gameObject;
            go.SetActive(false);                  // before its Start: no rail sounds, no attachment hooks, not in F45Lights.Live
            go.name = "F45 " + d.name + " (built to look at)";
            l.enabled = false;
            if (l.Parts != null) l.Parts.SetActive(false);
            var rb = go.GetComponent<Rigidbody>();
            if (rb != null) { rb.isKinematic = true; rb.useGravity = false; rb.detectCollisions = false; }
            foreach (var c in go.GetComponentsInChildren<Collider>(true)) if (c != null) c.enabled = false;
            go.transform.position = Vector3.zero;   // inactive, so unseen anywhere: at the origin its shape reads at full float precision
            built.Add(go);
            Plugin.Log.LogInfo($"[F45] {d.name} built to look at its grab points ({l.Grips.Count} grab point, pose {(l.Grips.Count > 0 && l.Grips[0].mainPose != null ? l.Grips[0].mainPose.name : "none")})");
            return go;
        }

        /// <summary>an object from Build handed back: destroyed</summary>
        public static void Release(GameObject go)
        {
            if (go != null && built.Remove(go)) UnityEngine.Object.Destroy(go);
        }

        sealed class Target
        {
            public HandPoseAsset Asset;
            public HandPoseData Computed;
            public bool FromFile, FromBuiltIn;
        }

        static readonly Dictionary<string, Target> targets = new Dictionary<string, Target>(StringComparer.OrdinalIgnoreCase);

        /// <summary>a group of grab points with a borrowed pose (a pot's rim, a prop's grips, a flashlight)</summary>
        sealed class Group
        {
            public HandPoseAsset Borrowed, Own;
            public int Axis;
            public bool FromFile, FromBuiltIn;
            public readonly List<GrabPoint> Points = new List<GrabPoint>();
        }

        static readonly Dictionary<string, Group> groups = new Dictionary<string, Group>(StringComparer.OrdinalIgnoreCase);
        static readonly Dictionary<GrabPoint, string> groupOf = new Dictionary<GrabPoint, string>();
        static readonly HashSet<string> dumped = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        static bool DumpWanted => Array.IndexOf(Environment.GetCommandLineArgs(), "-f45-dump-poses") >= 0;

        /// <summary>a pose asset this class made from a file or a built-in pose (the self-test accepts it where a borrowed
        /// pose is expected)</summary>
        internal static bool IsFilePose(HandPoseAsset a) => a != null && groups.Values.Any(g => g.Own == a);

        // ------------------------------------------------------------------------------------------ built-in poses
        static Dictionary<string, string> builtIn;          // name -> the resource's JSON, checked

        /// <summary>once, at the start: the poses embedded in the DLL (poses/NAME.json, put there by tools\build.py), each
        /// read as a file is. One log line names them. A bad one gets one warning and is not used. Never throws.</summary>
        internal static void LoadBuiltIn()
        {
            if (builtIn != null) return;
            builtIn = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var bad = new List<string>();
            try
            {
                var asm = typeof(PoseFiles).Assembly;
                foreach (var res in asm.GetManifestResourceNames().OrderBy(x => x, StringComparer.Ordinal))
                {
                    if (!res.StartsWith("poses/", StringComparison.Ordinal) || !res.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) continue;
                    var name = res.Substring(6, res.Length - 11);
                    try
                    {
                        string text;
                        using (var s = asm.GetManifestResourceStream(res))
                        using (var r = new StreamReader(s, Encoding.UTF8)) text = r.ReadToEnd();
                        if (HandPoseFile.TryParse(text, out _, out var why)) builtIn[name] = text;
                        else bad.Add($"{name} ({why})");
                    }
                    catch (Exception e) { bad.Add($"{name} ({e.Message})"); }
                }
            }
            catch (Exception e) { bad.Add("reading them: " + e.Message); }
            Plugin.Log.LogInfo(builtIn.Count > 0
                ? $"[F45] built-in hand poses: {string.Join(", ", builtIn.Keys.OrderBy(x => x, StringComparer.Ordinal).ToArray())}. A file of the same name in config\\F45Redux\\poses replaces one."
                : "[F45] built-in hand poses: none");
            foreach (var b in bad) Plugin.Log.LogWarning("[F45] a built-in hand pose is not used, the mod's other pose is: " + b);
        }

        /// <summary>the built-in pose of that name, the hand a file leaves out mirrored across the given local plane</summary>
        internal static bool BuiltIn(string name, int axis, out HandPoseData d)
        {
            d = null;
            LoadBuiltIn();
            if (!builtIn.TryGetValue(name, out var text)) return false;
            try
            {
                if (!HandPoseFile.TryParse(text, out d, out _, axis)) { d = null; return false; }
                if (string.IsNullOrEmpty(d.Name)) d.Name = name;
                return true;
            }
            catch (Exception) { d = null; return false; }
        }

        /// <summary>for the self-test: a group's state (false: no grab point of that name was ever made)</summary>
        internal static bool GroupState(string name, out HandPoseAsset own, out HandPoseAsset borrowed, out int axis, out bool fromFile, out bool fromBuiltIn, out List<GrabPoint> points)
        {
            own = borrowed = null; axis = 0; fromFile = fromBuiltIn = false; points = null;
            if (!groups.TryGetValue(name, out var g)) return false;
            own = g.Own; borrowed = g.Borrowed; axis = g.Axis; fromFile = g.FromFile; fromBuiltIn = g.FromBuiltIn;
            points = g.Points.Where(x => x != null).ToList();
            return true;
        }

        /// <summary>for the self-test: a computed pose's state (the pots' bodies)</summary>
        internal static bool TargetState(string name, out HandPoseAsset asset, out bool fromFile, out bool fromBuiltIn)
        {
            asset = null; fromFile = fromBuiltIn = false;
            if (!targets.TryGetValue(name, out var t)) return false;
            asset = t.Asset; fromFile = t.FromFile; fromBuiltIn = t.FromBuiltIn;
            return true;
        }

        /// <summary>the group name of a prop's main grips: a pot's rim, any other prop's grips</summary>
        internal static string GripGroup(string propId)
        {
            var r = F45Grips.Recipes.FirstOrDefault(x => x.Id == propId);
            return propId + (r != null && r.Kind == GripKind.PotRim ? "_Rim" : "_Grip");
        }

        /// <summary>a grab point made with a borrowed pose joins its group: with a file or a built-in pose it gets the
        /// group's own pose</summary>
        internal static void Use(GrabPoint gp, string name)
        {
            if (gp == null || gp.mainPose == null || string.IsNullOrEmpty(name)) return;
            if (!groups.TryGetValue(name, out var grp)) groups[name] = grp = new Group();
            if (gp.mainPose != grp.Own && gp.mainPose != grp.Borrowed)
            {
                grp.Borrowed = gp.mainPose;           // the borrowed item is loaded again for each level
                grp.Axis = HandPoseFile.MirrorAxisOf(grp.Borrowed);
            }
            grp.Points.RemoveAll(x => x == null);
            grp.Points.Add(gp);
            foreach (var dead in groupOf.Keys.Where(k => k == null).ToList()) groupOf.Remove(dead);
            groupOf[gp] = name;
            if (grp.Points.Count == 1 && !grp.FromFile) ApplyGroup(name, grp, true);
            gp.mainPose = (grp.FromFile || grp.FromBuiltIn) && grp.Own != null ? grp.Own : grp.Borrowed;
            if (DumpWanted && dumped.Add(name))
                Dump(name, BuiltIn(name, grp.Axis, out var bd) ? bd : HandPoseFile.FromAsset(grp.Borrowed, name),
                     BuiltIn(name, grp.Axis, out _) ? "its built-in pose" : "the pose borrowed from the game's " + grp.Borrowed.name);
        }

        /// <summary>no good file: the built-in pose (into the group's own asset, as a file's), else the borrowed pose.
        /// wasFile: a file was in use until now (one log line)</summary>
        static void UseDefault(string name, Group grp, bool wasFile)
        {
            grp.FromFile = false;
            if (BuiltIn(name, grp.Axis, out var d))
            {
                if (grp.Own == null) grp.Own = HandPoseFile.ToAsset(d, "F45_" + name);
                else HandPoseFile.CopyInto(d, grp.Own);
                grp.FromBuiltIn = true;
                foreach (var gp in grp.Points) if (gp != null) gp.mainPose = grp.Own;
                if (wasFile) Plugin.Log.LogInfo($"[F45] pose files: {name}.json is gone, the mod's built-in pose is back");
            }
            else
            {
                grp.FromBuiltIn = false;
                foreach (var gp in grp.Points) if (gp != null) gp.mainPose = grp.Borrowed;
                if (wasFile) Plugin.Log.LogInfo($"[F45] pose files: {name}.json is gone, the borrowed pose is back");
            }
        }

        static void ApplyGroup(string name, Group grp, bool first)
        {
            var path = Path.Combine(Folder, name + ".json");
            if (!File.Exists(path))
            {
                if (grp.FromFile || first) UseDefault(name, grp, grp.FromFile);
                return;
            }
            if (!HandPoseFile.TryRead(path, out var d, out var why, grp.Axis))
            {
                Plugin.Log.LogWarning($"[F45] pose files: {name}.json ignored ({why}). {(first ? "The mod's own pose is used." : "The pose stays as it was.")}");
                if (first) UseDefault(name, grp, false);
                return;
            }
            if (grp.Own == null) grp.Own = HandPoseFile.ToAsset(d, "F45_" + name);
            else HandPoseFile.CopyInto(d, grp.Own);
            grp.FromFile = true;
            grp.FromBuiltIn = false;
            int n = 0;
            foreach (var gp in grp.Points) if (gp != null) { gp.mainPose = grp.Own; n++; }
            Plugin.Log.LogInfo($"[F45] pose files: {name}.json {(first ? "used" : "applied again")} on {n} grab point(s) ({(d.HadRight && d.HadLeft ? "both hands" : (d.HadRight ? "the right hand, the left" : "the left hand, the right") + " mirrored across the grab point's local " + "xyz"[grp.Axis] + " plane")})");
        }
        static HandPoseFolder watch;
        static float nextPoll;

        /// <summary>a pose of the mod's own, by name: a file of that name replaces it now and whenever the file changes</summary>
        internal static void Register(string name, HandPoseAsset asset)
        {
            if (asset == null) return;
            var t = new Target { Asset = asset, Computed = HandPoseFile.FromAsset(asset, name) };
            targets[name] = t;
            Apply(name, t, true);
            if (DumpWanted && dumped.Add(name))
                Dump(name, BuiltIn(name, 0, out var bd) ? bd : t.Computed, BuiltIn(name, 0, out _) ? "its built-in pose" : "the pose it computes");
        }

        /// <summary>-f45-dump-poses: the pose a name uses when there is no file, into poses\builtin (not read from there)</summary>
        static void Dump(string name, HandPoseData d, string what)
        {
            try
            {
                var dir = Path.Combine(Folder, "builtin");
                Directory.CreateDirectory(dir);
                d.Notes = "the mod's pose without a file (" + what + "), written by -f45-dump-poses";
                File.WriteAllText(Path.Combine(dir, name + ".json"), HandPoseFile.ToJson(d), new UTF8Encoding(false));
                Plugin.Log.LogInfo($"[F45] pose files: {name} without a file ({what}) written to config\\F45Redux\\poses\\builtin");
            }
            catch (Exception e) { Plugin.Log.LogWarning($"[F45] pose files: writing the pose {name}: {e.Message}"); }
        }

        /// <summary>no good file: the built-in pose (copied into the asset, as a file's), else the computed one.
        /// wasFile: a file was in use until now (one log line)</summary>
        static void UseDefault(string name, Target t, bool wasFile)
        {
            t.FromFile = false;
            if (BuiltIn(name, 0, out var d))
            {
                HandPoseFile.CopyInto(d, t.Asset);
                t.FromBuiltIn = true;
                if (wasFile) Plugin.Log.LogInfo($"[F45] pose files: {name}.json is gone, the mod's built-in pose is back");
            }
            else
            {
                if (wasFile || t.FromBuiltIn) HandPoseFile.CopyInto(t.Computed, t.Asset);
                t.FromBuiltIn = false;
                if (wasFile) Plugin.Log.LogInfo($"[F45] pose files: {name}.json is gone, the computed pose is back");
            }
        }

        static void Apply(string name, Target t, bool first)
        {
            var path = Path.Combine(Folder, name + ".json");
            if (!File.Exists(path))
            {
                if (t.FromFile || first) UseDefault(name, t, t.FromFile);
                return;
            }
            if (!HandPoseFile.TryRead(path, out var d, out var why))
            {
                Plugin.Log.LogWarning($"[F45] pose files: {name}.json ignored ({why}). {(first ? "The mod's own pose is used." : "The pose stays as it was.")}");
                if (first) UseDefault(name, t, false);
                return;
            }
            HandPoseFile.CopyInto(d, t.Asset);
            t.FromFile = true;
            t.FromBuiltIn = false;
            Plugin.Log.LogInfo($"[F45] pose files: {name}.json {(first ? "used" : "applied again")} ({(d.HadRight && d.HadLeft ? "both hands" : d.HadRight ? "the right hand, the left mirrored" : "the left hand, the right mirrored")})");
        }

        /// <summary>from the grips' Update (the mod's levels) and the flashlights' kit (every sandbox level): files changed
        /// since the last look are applied</summary>
        internal static void Poll()
        {
            if ((targets.Count == 0 && groups.Count == 0) || Time.realtimeSinceStartup < nextPoll) return;
            nextPoll = Time.realtimeSinceStartup + 0.25f;
            if (watch == null) { watch = new HandPoseFolder(Folder); watch.Changed(); return; }    // Register read them already
            try
            {
                foreach (var name in watch.Changed())
                    if (targets.TryGetValue(name, out var t)) Apply(name, t, false);
                    else if (groups.TryGetValue(name, out var grp)) ApplyGroup(name, grp, false);
            }
            catch (Exception e) { Plugin.Log.LogWarning("[F45] pose files: " + e.Message); }
        }
    }
}
