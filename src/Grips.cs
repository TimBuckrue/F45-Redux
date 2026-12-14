// Friendly 45 Range: grab points and hand poses for the pickup props (Revision 2.9, notes/DESIGN.md).
// H3VR2 holds an item by a GrabPoint (Footlong.GrabPoint, a child of the item registered with its Interactable): the
// hand's palm is put on grabPoint * GetPalmHoldPose(hand) ("Wrist" pose matching), which is the palm of the grab
// point's HandPoseAsset (left and right poses authored per asset) after the shape's offset; HandAnimator.SetGrab shows
// that pose on the hand. Distance grabs teleport the item to the same target (InteractionHand.DistanceGrab), so the mod's
// DistanceGrabFix steps aside whenever a grab point was used.
// Here each pickup prop borrows the grab point of an H3VR2 item of similar shape: the item's prefab is loaded on demand
// through the content system (ItemDef.Prefab.GetHandleAsync, never instantiated, released when the level goes), the
// item's grab point is copied (its HandPoseAsset, shape, pose matching, grip sound) onto new grab points on the prop,
// placed from the prop's own geometry with the same relation to it as the item's grab point has to the item (a glass's
// axis and height for the can; a plate's edge for the clay pigeons, the 10-inch plate, and, turned upright, the pots'
// rims). Everything is tunable in Friendly45Range.grips.json next to the DLL (read again when it changes).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using Footlong;
using Footlong.Content;
using Newtonsoft.Json;
using UnityEngine;

namespace Friendly45Range
{
    /// <summary>one prop's entry in Friendly45Range.grips.json</summary>
    public class GripEntry
    {
        public bool enabled = true;
        public string item;            // the H3VR2 item whose grab point (and hand pose) is borrowed
        public string grabPoint;       // that item's grab point object
        public string shape;           // "point": a fixed grip; "borrowed": the item's own grab shape (a glass: around its axis)
        public float[] position;       // the grab point in the prop's frame, meters (null: computed from the prop's geometry)
        public float[] rotation;       // its rotation in the prop's frame, degrees (Unity Euler x, y, z)
        public float[] axis;           // copies of the grab point are turned about this axis of the prop (through its origin)
        public int copies = 1;         // how many grab points around that axis (the hand takes the nearest)
        public float[] move;           // nudge: moves the prop in the hand along its own x, y, z (meters)
        public float[] turn;           // nudge: turns the prop in the hand about its own x, y, z (degrees), pivoting at the grip
        public string about;           // written by the plugin: what x, y, z are for this prop (not read)
    }

    public class GripFile
    {
        public string[] help;
        public Dictionary<string, GripEntry> props = new Dictionary<string, GripEntry>();
    }

    internal enum GripKind { Free, Cylinder, DiscRim, PotRim }

    /// <summary>the authored first pass: which item each prop borrows from and how its geometry is read</summary>
    internal sealed class GripRecipe
    {
        public string Id, Item, GrabPoint, Shape, About;
        public GripKind Kind;
        public int Copies;
    }

    /// <summary>a prop's geometry from its own mesh (body-local, unscaled), as the grip rules need it</summary>
    internal sealed class PropShape
    {
        public GripKind Kind;
        public float Scale = 1f;
        public Vector3 Axis, Side, Center;
        public float Lo, Hi, Radius, RimTop, RimRadius;

        public override string ToString() =>
            $"{Kind}, scale {Scale:0.###}, axis {Fmt(Axis)}, center {Fmt(Center)}, along the axis {Lo * Scale:0.####}..{Hi * Scale:0.####} m, radius {Radius * Scale:0.####} m" +
            (Kind == GripKind.DiscRim ? $", top of the widest band {RimTop * Scale:0.####} m" : Kind == GripKind.PotRim ? $", rim top {RimTop * Scale:0.####} m, rim radius {RimRadius * Scale:0.####} m" : "");

        internal static string Fmt(Vector3 v) => $"({v.x:0.####}, {v.y:0.####}, {v.z:0.####})";
    }

    /// <summary>a borrowed H3VR2 item: its prefab held through the content system while the level is up</summary>
    internal sealed class GripBorrow
    {
        public string Item;
        public ItemDef Def;
        public IContentLoadRequest<GameObject> Req;
        public ObjectHandle<GameObject> Handle;
        public GameObject Prefab;
        public string Error;
        public bool Done;
        public Bounds Bounds;           // the item's renderers in its root's space

        public GrabPoint Find(string name)
        {
            if (Prefab == null) return null;
            var all = Prefab.GetComponentsInChildren<GrabPoint>(true).Where(g => g != null && g.mainPose != null).ToList();
            if (string.IsNullOrEmpty(name)) return all.FirstOrDefault();
            return all.FirstOrDefault(g => g.name == name);
        }

        public string PointNames => Prefab == null ? "" : string.Join(", ", Prefab.GetComponentsInChildren<GrabPoint>(true).Where(g => g != null).Select(g => g.name + (g.mainPose != null ? " (" + g.mainPose.name + ")" : " (no pose)")));
    }

    /// <summary>a validated entry, ready to build grab points from</summary>
    internal sealed class GripSetting
    {
        public bool Enabled;
        public string Item, GrabPoint, Shape;
        public Vector3 Position, Move, Turn, Axis;
        public Quaternion Rotation;
        public int Copies;
        public GripBorrow Borrow;
        public GrabPoint Source;
        public string Summary;
    }

    public class F45Grips : MonoBehaviour
    {
        internal static F45Grips Current;
        internal const string FileName = "Friendly45Range.grips.json";
        internal static string DefaultPath => Path.Combine(Plugin.PluginDir ?? ".", FileName);

        internal static readonly GripRecipe[] Recipes =
        {
            new GripRecipe { Id = "SodaCanSarge", Kind = GripKind.Cylinder, Item = "LootItem_JuiceGlass", GrabPoint = "_Grab", Shape = "borrowed", Copies = 1,
                About = "the can stands on its bottom: y runs up its axis (+y: the can rises in the hand); x and z are across it" },
            new GripRecipe { Id = "ClayPotSmall", Kind = GripKind.PotRim, Item = "LootItem_Plate_Small", GrabPoint = "_Grab1", Shape = "point", Copies = 8,
                About = "the pot stands on its base, open side up: y runs up its axis (+y: the pot rises in the hand); x points from its axis out to the grip on the rim (+x: the hand slides toward the inside of the pot)" },
            new GripRecipe { Id = "ClayPotLarge", Kind = GripKind.PotRim, Item = "LootItem_Plate_Small", GrabPoint = "_Grab1", Shape = "point", Copies = 8,
                About = "the pot stands on its base, open side up: y runs up its axis (+y: the pot rises in the hand); x points from its axis out to the grip on the rim (+x: the hand slides toward the inside of the pot)" },
            new GripRecipe { Id = "ClayPigeonSmall", Kind = GripKind.DiscRim, Item = "LootItem_Plate_Small", GrabPoint = "_Grab1", Shape = "point", Copies = 8,
                About = "the pigeon lies dome up: y is its axis (+y: it rises in the hand, toward the thumb side); x points from its center out to the grip on the edge (+x: the edge goes deeper into the hand)" },
            new GripRecipe { Id = "ClayPigeonLarge", Kind = GripKind.DiscRim, Item = "LootItem_Plate_Large", GrabPoint = "_Grab1", Shape = "point", Copies = 8,
                About = "the pigeon lies dome up: y is its axis (+y: it rises in the hand, toward the thumb side); x points from its center out to the grip on the edge (+x: the edge goes deeper into the hand)" },
            new GripRecipe { Id = "SteelPlate10InchRound", Kind = GripKind.DiscRim, Item = "LootItem_Plate_Large", GrabPoint = "_Grab1", Shape = "point", Copies = 8,
                About = "z is the plate's axis (its face; +z: the plate moves toward the thumb side); x points from its center out to the grip on the edge (+x: the edge goes deeper into the hand)" },
        };

        internal string FilePath;
        DateTime stamp;
        float nextPoll;
        bool fileBad, firstDone;
        LevelBuilder b;
        GripFile file;                                                                   // as last read (or written)
        readonly Dictionary<string, PropShape> shapes = new Dictionary<string, PropShape>();
        readonly Dictionary<string, GripBorrow> borrows = new Dictionary<string, GripBorrow>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, GripSetting> inUse = new Dictionary<string, GripSetting>();
        readonly Dictionary<string, string> lastJson = new Dictionary<string, string>();
        readonly HashSet<string> waiting = new HashSet<string>();                         // ids waiting for an item to load
        readonly List<F45Grabbable> registered = new List<F45Grabbable>();
        readonly HashSet<F45Grabbable> pending = new HashSet<F45Grabbable>();
        internal int Reloads, Applied, Rejected, FileWrites;
        internal readonly List<string> Events = new List<string>();
        static readonly Dictionary<string, ItemDef> itemDefs = new Dictionary<string, ItemDef>(StringComparer.OrdinalIgnoreCase);

        internal bool Ready => firstDone && borrows.Values.All(x => x.Done);
        internal IReadOnlyDictionary<string, GripSetting> Settings => inUse;
        internal IReadOnlyDictionary<string, PropShape> Shapes => shapes;

        void Note(string s)
        {
            Events.Add(s);
            if (Events.Count > 200) Events.RemoveAt(0);
            Plugin.Log.LogInfo("[Friendly45] grips: " + s);
        }

        // ------------------------------------------------------------------------------------------------ setup
        internal static void Setup(LevelBuilder b, SceneData data, byte[] bin)
        {
            var g = b.gameObject.AddComponent<F45Grips>();
            Current = g;
            try { g.Init(b, data, bin); }
            catch (Exception e) { Plugin.Log.LogError("[Friendly45] grips: " + e); }
        }

        void Init(LevelBuilder lb, SceneData data, byte[] bin)
        {
            b = lb;
            FilePath = DefaultPath;
            itemDefs.Clear();       // looked up again each level (the content system may have been initialized again)
            foreach (var g in b.Grabbables) Register(g);
            // the props' shapes (one per prop id), from their own meshes in the cache
            foreach (var r in Recipes)
            {
                var prop = data.props?.FirstOrDefault(p => p.id == r.Id && (p.mask & b.Mask) != 0);
                if (prop == null) continue;
                var body = data.bodies.FirstOrDefault(x => x.path == prop.path);
                var pts = new List<Vector3>();
                foreach (var ri in data.renderers)
                {
                    if (ri.body_path != prop.path || ri.hidden || ri.mesh < 0 || ri.space != "body" || (ri.mask & b.Mask) == 0) continue;
                    var m = data.meshes[ri.mesh];
                    for (int i = 0; i < m.v; i++)
                    {
                        long o = m.off + 12L * i;
                        if (o + 12 > bin.Length) break;
                        pts.Add(new Vector3(BitConverter.ToSingle(bin, (int)o), BitConverter.ToSingle(bin, (int)o + 4), BitConverter.ToSingle(bin, (int)o + 8)));
                    }
                }
                if (pts.Count < 4) { Note($"{r.Id}: no mesh to measure; free hold"); continue; }
                var s = Measure(r.Kind, pts, body?.scale != null && body.scale.Length > 0 ? body.scale[0] : 1f);
                shapes[r.Id] = s;
                Note($"{r.Id}: shape {s}");
            }
            ReadFile(out _);
            foreach (var id in Ids()) { var e = EntryFor(id); if (e != null && !string.IsNullOrEmpty(e.item)) StartBorrow(e.item); }
            Note($"settings file {FilePath} ({(File.Exists(FilePath) ? "found" : "not there yet: written with the computed defaults once the borrowed items have loaded")}); {registered.Count} pickup props");
        }

        /// <summary>the prop ids this level has grabbable props of (with a recipe or a user entry)</summary>
        IEnumerable<string> Ids()
        {
            var have = new HashSet<string>(registered.Where(g => g != null && g.PropId != null).Select(g => g.PropId));
            return have.Where(id => Recipes.Any(r => r.Id == id) || (file?.props != null && file.props.ContainsKey(id)));
        }

        internal void Register(F45Grabbable g)
        {
            if (g == null || registered.Contains(g)) return;
            registered.Add(g);
            if (firstDone && g.PropId != null && inUse.ContainsKey(g.PropId)) Attach(g);
        }

        static GripRecipe RecipeOf(string id) => Recipes.FirstOrDefault(r => r.Id == id);

        /// <summary>the entry for a prop: the file's, filled with the recipe where the file says nothing</summary>
        GripEntry EntryFor(string id)
        {
            var r = RecipeOf(id);
            GripEntry e = null;
            if (file?.props != null) file.props.TryGetValue(id, out e);
            if (e == null && r == null) return null;
            var o = new GripEntry
            {
                enabled = e?.enabled ?? true,
                item = !string.IsNullOrEmpty(e?.item) ? e.item : r?.Item,
                grabPoint = e != null && e.grabPoint != null ? e.grabPoint : r?.GrabPoint,
                shape = !string.IsNullOrEmpty(e?.shape) ? e.shape : (r?.Shape ?? "point"),
                position = e?.position, rotation = e?.rotation,
                axis = e?.axis, copies = e != null ? e.copies : (r?.Copies ?? 1),
                move = e?.move, turn = e?.turn,
            };
            if (e == null && r != null) o.axis = null;      // from the shape
            return o;
        }

        // ------------------------------------------------------------------------------------------------ geometry
        static PropShape Measure(GripKind kind, List<Vector3> pts, float scale)
        {
            var mn = pts[0]; var mx = pts[0];
            foreach (var p in pts) { mn = Vector3.Min(mn, p); mx = Vector3.Max(mx, p); }
            var c = (mn + mx) * 0.5f; var ext = mx - mn;
            int ax;
            if (kind == GripKind.PotRim) ax = 1;
            else if (kind == GripKind.DiscRim) ax = ext.x <= ext.y && ext.x <= ext.z ? 0 : ext.y <= ext.z ? 1 : 2;
            else
            {
                float dx = Mathf.Abs(ext.x - (ext.y + ext.z) * 0.5f), dy = Mathf.Abs(ext.y - (ext.x + ext.z) * 0.5f), dz = Mathf.Abs(ext.z - (ext.x + ext.y) * 0.5f);
                ax = dx >= dy && dx >= dz ? 0 : dy >= dz ? 1 : 2;
            }
            var s = new PropShape { Kind = kind, Scale = Mathf.Max(1e-4f, Mathf.Abs(scale)), Center = c };
            s.Axis = ax == 0 ? Vector3.right : ax == 1 ? Vector3.up : Vector3.forward;
            s.Side = ax == 0 ? Vector3.forward : Vector3.right;
            float lo = float.MaxValue, hi = float.MinValue, rad = 0f;
            var along = new List<(float a, float r)>(pts.Count);
            foreach (var p in pts)
            {
                var d = p - c; float a = Vector3.Dot(d, s.Axis); float r = (d - a * s.Axis).magnitude;
                along.Add((a, r)); lo = Mathf.Min(lo, a); hi = Mathf.Max(hi, a); rad = Mathf.Max(rad, r);
            }
            s.Lo = lo; s.Hi = hi; s.Radius = rad;
            if (kind == GripKind.DiscRim) s.RimTop = along.Where(x => x.r >= rad * 0.97f).Select(x => x.a).DefaultIfEmpty(hi).Max();
            if (kind == GripKind.PotRim)
            {
                s.RimTop = hi;
                s.RimRadius = along.Where(x => x.a >= hi - 0.1f * (hi - lo)).Select(x => x.r).DefaultIfEmpty(rad).Max();
            }
            return s;
        }

        /// <summary>the item's grab point placed on the prop with the same relation to the prop's geometry as it has to the
        /// item's (positions in meters in the prop's frame)</summary>
        static bool Defaults(PropShape s, GripBorrow bw, GrabPoint src, out Vector3 pos, out Quaternion rot, out string how)
        {
            pos = Vector3.zero; rot = Quaternion.identity; how = "";
            var root = bw.Prefab.transform;
            var gp = root.InverseTransformPoint(src.transform.position);
            var gr = Quaternion.Inverse(root.rotation) * src.transform.rotation;
            var bb = bw.Bounds; var c = bb.center; var d = gp - c;
            float S = s.Scale;
            switch (s.Kind)
            {
                case GripKind.Cylinder:
                {
                    // the item's axis is its grab point's forward (a Cylinder grab shape runs along it)
                    var ai = (gr * Vector3.forward).normalized;
                    float lo = float.MaxValue, hi = float.MinValue;
                    foreach (var k in Corners(bb)) { float a = Vector3.Dot(k - c, ai); lo = Mathf.Min(lo, a); hi = Mathf.Max(hi, a); }
                    float t = hi > lo ? (Vector3.Dot(d, ai) - lo) / (hi - lo) : 0.5f;
                    var perp = d - Vector3.Dot(d, ai) * ai;
                    var map = Quaternion.FromToRotation(ai, s.Axis);
                    pos = S * s.Center + S * (s.Lo + t * (s.Hi - s.Lo)) * s.Axis + map * perp;
                    rot = map * gr;
                    how = $"on the axis at {t:P0} of the height (as on the item: {bb.size.y * 1000f:0} mm tall, {bb.size.x * 1000f:0} mm across; the prop {S * (s.Hi - s.Lo) * 1000f:0} mm tall, {S * s.Radius * 2000f:0} mm across)";
                    return true;
                }
                case GripKind.DiscRim:
                case GripKind.PotRim:
                {
                    // the item is a plate: its thin axis is its normal; the grab point sits a little inside its edge, a little above its top
                    var sz = bb.size; int thin = sz.x <= sz.y && sz.x <= sz.z ? 0 : sz.y <= sz.z ? 1 : 2;
                    var ni = thin == 0 ? Vector3.right : thin == 1 ? Vector3.up : Vector3.forward;
                    if (Vector3.Dot(d, ni) < 0f) ni = -ni;
                    var radial = d - Vector3.Dot(d, ni) * ni;
                    if (radial.magnitude < 1e-4f) { how = "the item's grab point is not near its edge"; return false; }
                    var ui = radial.normalized;
                    float ri = 0f; foreach (var k in Corners(bb)) { var kd = k - c; ri = Mathf.Max(ri, (kd - Vector3.Dot(kd, ni) * ni).magnitude); }
                    ri /= Mathf.Sqrt(2f);      // the box's corner radius back to the disc's (a square box around a round plate)
                    ri = Mathf.Max(ri, radial.magnitude);
                    float inset = ri - radial.magnitude;
                    float up = Vector3.Dot(d, ni) - bb.extents[thin];
                    var rel = Quaternion.Inverse(Quaternion.LookRotation(Vector3.Cross(ui, ni), ni)) * gr;
                    if (s.Kind == GripKind.DiscRim)
                    {
                        Vector3 U = s.Side, N = s.Axis;
                        pos = S * s.Center + (S * s.Radius - inset) * U + (S * s.RimTop + up) * N;
                        rot = Quaternion.LookRotation(Vector3.Cross(U, N), N) * rel;
                        how = $"on the edge: {inset * 1000f:0.#} mm in from it and {up * 1000f:0.#} mm above the top of its widest band (as on the item's {ri * 2000f:0} mm plate)";
                    }
                    else
                    {
                        // a pot's rim is the plate's edge turned upright: the plate's outward edge -> up, its top face -> out of the pot
                        Vector3 Y = s.Axis, U = s.Side;
                        pos = S * s.Center + (S * s.RimRadius + up) * U + (S * s.RimTop - inset) * Y;
                        rot = Quaternion.LookRotation(Vector3.Cross(Y, U), U) * rel;
                        how = $"on the rim: {inset * 1000f:0.#} mm below its top and {up * 1000f:0.#} mm out from its outer wall (the item's plate-edge grip turned upright)";
                    }
                    return true;
                }
            }
            how = "no rule for this prop: give position and rotation";
            return false;
        }

        static IEnumerable<Vector3> Corners(Bounds bb)
        {
            for (int i = 0; i < 8; i++)
                yield return bb.center + Vector3.Scale(bb.extents, new Vector3((i & 1) != 0 ? 1 : -1, (i & 2) != 0 ? 1 : -1, (i & 4) != 0 ? 1 : -1));
        }

        // ------------------------------------------------------------------------------------------------ borrowing
        static ItemDef FindItem(string name)
        {
            if (itemDefs.Count == 0)
                foreach (var d in ContentLoadManager.GetAssetsOfType<ItemDef>())
                {
                    if (d == null) continue;
                    if (!itemDefs.ContainsKey(d.name)) itemDefs[d.name] = d;
                    try { var rid = d.RefId.RefId; if (rid != null) { var tail = rid.Substring(rid.LastIndexOf('/') + 1); if (!itemDefs.ContainsKey(tail)) itemDefs[tail] = d; } } catch (Exception) { }
                }
            return itemDefs.TryGetValue(name, out var x) ? x : null;
        }

        GripBorrow StartBorrow(string item)
        {
            if (borrows.TryGetValue(item, out var bw)) return bw;
            bw = new GripBorrow { Item = item };
            borrows[item] = bw;
            try
            {
                bw.Def = FindItem(item);
                if (bw.Def == null)
                {
                    var near = itemDefs.Keys.Where(k => k.IndexOf(item.Split('_').Last(), StringComparison.OrdinalIgnoreCase) >= 0).Take(6);
                    bw.Error = $"no H3VR2 item named {item} (similar: {string.Join(", ", near)})"; bw.Done = true;
                }
                else bw.Req = bw.Def.Prefab.GetHandleAsync();
            }
            catch (Exception e) { bw.Error = "loading " + item + ": " + e.Message; bw.Done = true; }
            if (bw.Done) Note(bw.Error);
            return bw;
        }

        void PollBorrows()
        {
            foreach (var bw in borrows.Values)
            {
                if (bw.Done || bw.Req == null || !bw.Req.Completed) continue;
                bw.Done = true;
                try
                {
                    bw.Handle = bw.Req.Handle;
                    bw.Prefab = bw.Handle?.Object;
                    if (bw.Prefab == null) { bw.Error = bw.Item + ": its prefab did not load"; Note(bw.Error); continue; }
                    var root = bw.Prefab.transform;
                    bool any = false; var bb = new Bounds();
                    foreach (var mf in bw.Prefab.GetComponentsInChildren<MeshFilter>(true))
                    {
                        if (mf.sharedMesh == null) continue;
                        var mr = mf.GetComponent<MeshRenderer>();
                        if (mr == null || !mr.enabled) continue;       // drawn parts only (helper cubes are not the item's shape)
                        var mb = mf.sharedMesh.bounds;
                        foreach (var k in Corners(mb))
                        {
                            var p = root.InverseTransformPoint(mf.transform.TransformPoint(k));
                            if (!any) { bb = new Bounds(p, Vector3.zero); any = true; } else bb.Encapsulate(p);
                        }
                    }
                    bw.Bounds = bb;
                    Note($"{bw.Item}: prefab loaded through the content system (held until the level is left); its renderers {bb.size.x * 1000f:0} x {bb.size.y * 1000f:0} x {bb.size.z * 1000f:0} mm; grab points: {bw.PointNames}");
                }
                catch (Exception e) { bw.Error = bw.Item + ": " + e.Message; Note(bw.Error); }
            }
        }

        // ------------------------------------------------------------------------------------------------ the file
        bool ReadFile(out string why)
        {
            why = null;
            try
            {
                if (!File.Exists(FilePath)) { stamp = default; return false; }
                stamp = File.GetLastWriteTimeUtc(FilePath);
                var text = File.ReadAllText(FilePath);
                var f = JsonConvert.DeserializeObject<GripFile>(text);
                if (f == null) throw new JsonException("empty file");
                if (f.props == null) f.props = new Dictionary<string, GripEntry>();
                file = f; fileBad = false;
                return true;
            }
            catch (Exception e)
            {
                fileBad = true;
                why = e.Message;
                Note($"{FilePath} could not be read ({e.Message}); the settings in use stay as they were, and the file is not overwritten");
                return false;
            }
        }

        static float R4(float v) => (float)System.Math.Round(v, 4);
        static float R1(float v) => (float)System.Math.Round(v, 1);
        static float Ang(float a) { a %= 360f; if (a > 180f) a -= 360f; if (a < -180f) a += 360f; return R1(a); }

        /// <summary>write the file with every prop of this level filled in (the user's values kept); only when something is missing</summary>
        void WriteFile(string why)
        {
            if (fileBad) return;
            var f = file ?? new GripFile();
            f.help = new[]
            {
                "Friendly 45 Range: how each prop sits in the hand. Edit, save, and grab the prop again (read about once a second while a Friendly 45 level is loaded).",
                "position: the grab point in the prop's frame, meters. rotation: its turn in the prop's frame, degrees (Unity Euler x, y, z). Both are computed from the prop's shape the first time; set them to null to compute them again (for example after changing item).",
                "move: slides the prop in the hand along its own x, y, z (meters; 0.01 = 1 cm). turn: turns the prop in the hand about its own x, y, z (degrees), pivoting at the grip. 'about' says which way x, y, z point for that prop.",
                "item / grabPoint: the H3VR2 item whose hand pose is borrowed (left and right hands come from that pose). shape: point (one fixed grip) or borrowed (the item's own grab shape).",
                "copies / axis: that many grab points around the prop's axis; the hand takes the nearest. enabled: false = the game's free hold (held where touched).",
            };
            if (f.props == null) f.props = new Dictionary<string, GripEntry>();
            foreach (var id in Ids())
            {
                f.props.TryGetValue(id, out var e);
                var full = EntryFor(id);
                if (full == null) continue;
                var r = RecipeOf(id);
                if (e == null) e = new GripEntry();
                e.enabled = full.enabled; e.item = full.item; e.grabPoint = full.grabPoint; e.shape = full.shape; e.copies = full.copies;
                if (inUse.TryGetValue(id, out var st) && (e.position == null || e.rotation == null))
                {
                    // what is in use without the nudges (move/turn stay separate)
                    var p0 = st.Position; var q0 = st.Rotation.eulerAngles;
                    e.position = new[] { R4(p0.x), R4(p0.y), R4(p0.z) };
                    e.rotation = new[] { Ang(q0.x), Ang(q0.y), Ang(q0.z) };
                }
                if (e.axis == null && inUse.TryGetValue(id, out var st2)) e.axis = new[] { R4(st2.Axis.x), R4(st2.Axis.y), R4(st2.Axis.z) };
                if (e.move == null) e.move = new[] { 0f, 0f, 0f };
                if (e.turn == null) e.turn = new[] { 0f, 0f, 0f };
                e.about = r?.About ?? e.about;
                f.props[id] = e;
            }
            try
            {
                var text = JsonConvert.SerializeObject(f, Formatting.Indented, new JsonSerializerSettings { Culture = CultureInfo.InvariantCulture });
                // number lists on one line, so each entry reads at a glance
                text = Regex.Replace(text, @"\[\s*(-?[0-9.eE+\-]+(?:\s*,\s*-?[0-9.eE+\-]+)*)\s*\]", m => "[" + Regex.Replace(m.Groups[1].Value, @"\s*,\s*", ", ") + "]");
                File.WriteAllText(FilePath, text);
                stamp = File.GetLastWriteTimeUtc(FilePath);
                file = f; FileWrites++;
                Note($"{FilePath} written ({why})");
            }
            catch (Exception e) { Note($"{FilePath} could not be written: {e.Message}"); stamp = default; }
        }

        // ------------------------------------------------------------------------------------------------ validation
        static bool Num3(float[] a, float limit, out Vector3 v, out string why, string what)
        {
            v = Vector3.zero; why = null;
            if (a == null) return true;
            if (a.Length != 3) { why = what + " must be 3 numbers"; return false; }
            if (a.Any(x => float.IsNaN(x) || float.IsInfinity(x) || Mathf.Abs(x) > limit)) { why = $"{what} must be numbers within +-{limit}"; return false; }
            v = new Vector3(a[0], a[1], a[2]);
            return true;
        }

        /// <summary>a prop's entry checked and resolved; false with the reason when it cannot be used</summary>
        bool Resolve(string id, out GripSetting st, out string why)
        {
            st = null; why = null;
            var e = EntryFor(id);
            if (e == null) { why = "no entry and no built-in grip for this prop"; return false; }
            st = new GripSetting { Enabled = e.enabled, Item = e.item, GrabPoint = e.grabPoint, Shape = (e.shape ?? "point").Trim().ToLowerInvariant() };
            if (!e.enabled) { st.Summary = "switched off (free hold)"; return true; }
            if (st.Shape != "point" && st.Shape != "borrowed") { why = "shape must be \"point\" or \"borrowed\""; return false; }
            if (string.IsNullOrEmpty(e.item)) { why = "item is empty"; return false; }
            var bw = StartBorrow(e.item);
            if (!bw.Done) { why = "waiting"; return false; }
            if (bw.Error != null) { why = bw.Error; return false; }
            var src = bw.Find(e.grabPoint);
            if (src == null) { why = $"{e.item} has no grab point '{e.grabPoint}' with a hand pose (it has: {bw.PointNames})"; return false; }
            st.Borrow = bw; st.Source = src;
            if (!Num3(e.position, 2f, out var pos, out why, "position") || !Num3(e.rotation, 100000f, out var eul, out why, "rotation")
                || !Num3(e.move, 0.5f, out st.Move, out why, "move") || !Num3(e.turn, 360f, out st.Turn, out why, "turn") || !Num3(e.axis, 10f, out var axis, out why, "axis"))
                return false;
            if (e.copies < 1 || e.copies > 32) { why = "copies must be 1 to 32"; return false; }
            st.Copies = e.copies;
            shapes.TryGetValue(id, out var shape);
            string how = "from the file";
            if (e.position == null || e.rotation == null)
            {
                if (shape == null || !Defaults(shape, bw, src, out var dp, out var dq, out how)) { why = "position and rotation are needed (" + (shape == null ? "this prop has no built-in rule" : how) + ")"; return false; }
                if (e.position == null) pos = dp;
                if (e.rotation == null) eul = dq.eulerAngles;
                how = "computed: " + how;
            }
            st.Position = pos; st.Rotation = Quaternion.Euler(eul);
            if (e.axis == null) axis = shape != null ? shape.Axis : Vector3.up;
            if (axis.sqrMagnitude < 1e-6f) { why = "axis must not be zero"; return false; }
            st.Axis = axis.normalized;
            st.Summary = $"{e.item}/{src.name} (pose {src.mainPose.name}), {st.Copies} grab point(s) around {PropShape.Fmt(st.Axis)}, shape {(st.Shape == "point" ? "point" : "borrowed " + ShapeName(src))}, position {PropShape.Fmt(st.Position)} m, rotation ({eul.x:0.#}, {eul.y:0.#}, {eul.z:0.#}), move {PropShape.Fmt(st.Move)}, turn {PropShape.Fmt(st.Turn)} ({how})";
            return true;
        }

        static readonly FieldInfo shapeField = typeof(GrabPoint).GetField("shape", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        static string ShapeName(GrabPoint g) { try { return shapeField?.GetValue(g)?.ToString() ?? "?"; } catch (Exception) { return "?"; } }

        /// <summary>(re)apply one prop id's entry; held props get it when let go</summary>
        void ApplyId(string id, string reason)
        {
            if (!Resolve(id, out var st, out var why))
            {
                if (why == "waiting") { waiting.Add(id); return; }
                Rejected++;
                Note($"{id}: entry rejected ({why}); {(inUse.ContainsKey(id) ? "the previous setting stays" : "free hold")}");
                return;
            }
            waiting.Remove(id);
            inUse[id] = st;
            Applied++;
            int now = 0, later = 0;
            foreach (var g in registered)
            {
                if (g == null || g.PropId != id) continue;
                if (g.Interactable != null && g.Interactable.IsBeingHeld) { pending.Add(g); later++; }
                else { Attach(g); now++; }
            }
            Note($"{id}: {reason}: {st.Summary}; applied to {now} prop(s){(later > 0 ? $", {later} held (applied when let go)" : "")}");
        }

        // ------------------------------------------------------------------------------------------------ grab points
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

        /// <summary>the prop's grab points from the setting in use (or none: the free hold)</summary>
        internal void Attach(F45Grabbable g)
        {
            if (g == null || g.Interactable == null) return;
            Detach(g);
            GripSetting st = null;
            if (g.PropId == null || !inUse.TryGetValue(g.PropId, out st) || !st.Enabled || st.Source == null) { g.GripNote = st != null && !st.Enabled ? "free hold (switched off)" : "free hold"; return; }
            float S = g.transform.lossyScale.x;
            if (Mathf.Abs(S) < 1e-4f) S = 1f;
            // the nudges: the prop moves by `move` and turns by `turn` in its own frame, about the grip
            var tq = Quaternion.Euler(st.Turn);
            var pos = st.Position - st.Move;
            var rot = Quaternion.Inverse(tq) * st.Rotation;
            for (int k = 0; k < st.Copies; k++)
            {
                var around = Quaternion.AngleAxis(360f * k / st.Copies, st.Axis);
                var go = new GameObject("F45 grip " + k);
                go.SetActive(false);
                go.transform.SetParent(g.transform, false);
                go.transform.localPosition = (around * pos) / S;
                go.transform.localRotation = around * rot;
                go.transform.localScale = Vector3.one / S;          // the grab point's own scale stays 1 (poses are in meters)
                var gp = go.AddComponent<GrabPoint>();
                CopyGrabPoint(st.Source, gp);
                if (st.Shape == "point" && shapeField != null) { try { shapeField.SetValue(gp, Enum.ToObject(shapeField.FieldType, 0)); } catch (Exception) { } }
                go.SetActive(true);
                g.Interactable.AddGrabPoint(gp);
                g.GripPoints.Add(gp);
            }
            g.GripNote = st.Summary;
            g.GripSetting = st;
        }

        internal static void Detach(F45Grabbable g)
        {
            if (g == null) return;
            foreach (var gp in g.GripPoints)
            {
                if (gp == null) continue;
                try { if (g.Interactable != null) g.Interactable.RemoveGrabPoint(gp); } catch (Exception) { }
                Destroy(gp.gameObject);
            }
            g.GripPoints.Clear();
            g.GripSetting = null;
        }

        internal void OnDropped(F45Grabbable g)
        {
            if (g != null && pending.Remove(g)) { Attach(g); Note($"{g.PropId}: the new setting applied to {g.name} now that it was let go"); }
        }

        // ------------------------------------------------------------------------------------------------ per frame
        void Update()
        {
            try
            {
                if (!firstDone)
                {
                    PollBorrows();
                    if (borrows.Values.All(x => x.Done))
                    {
                        firstDone = true;
                        foreach (var id in Ids()) ApplyId(id, "first setting");
                        bool missing = !fileBad && (file == null || Ids().Any(id => !file.props.TryGetValue(id, out var e) || e == null || e.position == null || e.rotation == null));
                        if (missing) WriteFile(file == null ? "first run: the computed defaults" : "entries added for props it did not have");
                        foreach (var id in Ids()) lastJson[id] = JsonOf(id);
                    }
                    return;
                }
                PollBorrows();
                if (waiting.Count > 0)
                    foreach (var id in waiting.ToList()) { var e = EntryFor(id); if (e == null || StartBorrow(e.item).Done) ApplyId(id, "item loaded"); }
                if (Time.realtimeSinceStartup < nextPoll) return;
                nextPoll = Time.realtimeSinceStartup + 1f;
                foreach (var g in pending.ToList()) if (g == null) pending.Remove(g); else if (g.Interactable == null || !g.Interactable.IsBeingHeld) OnDropped(g);
                if (!File.Exists(FilePath))
                {
                    if (stamp != default || file == null) { file = file ?? new GripFile(); WriteFile("the file was missing"); }
                    return;
                }
                var t = File.GetLastWriteTimeUtc(FilePath);
                if (t == stamp) return;
                Reloads++;
                if (!ReadFile(out _)) { stamp = t; return; }
                Note($"{FilePath} changed: read again");
                foreach (var id in Ids())
                {
                    var j = JsonOf(id);
                    if (lastJson.TryGetValue(id, out var old) && old == j) continue;
                    lastJson[id] = j;
                    ApplyId(id, "file changed");
                }
            }
            catch (Exception e) { Plugin.Log.LogWarning("[Friendly45] grips: " + e.Message); }
        }

        string JsonOf(string id)
        {
            GripEntry e = null;
            if (file?.props != null) file.props.TryGetValue(id, out e);
            if (e == null) return "";
            var c = new GripEntry { enabled = e.enabled, item = e.item, grabPoint = e.grabPoint, shape = e.shape, position = e.position, rotation = e.rotation, axis = e.axis, copies = e.copies, move = e.move, turn = e.turn };
            return JsonConvert.SerializeObject(c);
        }

        /// <summary>the self-test reads and edits a copy of the file (never the player's)</summary>
        internal void UseFile(string path)
        {
            FilePath = string.IsNullOrEmpty(path) ? DefaultPath : path;
            stamp = DateTime.MinValue;
            nextPoll = 0f;
            Note("settings file now " + FilePath);
        }

        internal string PoseNameOf(string id) => inUse.TryGetValue(id, out var st) && st.Source != null ? st.Source.mainPose.name : null;

        void OnDestroy()
        {
            // the borrowed prefabs go back to the content system with the level
            int n = 0;
            foreach (var bw in borrows.Values)
            {
                try
                {
                    if (bw.Handle == null && bw.Req != null)
                    {
                        if (!bw.Req.Completed) bw.Req.WaitForCompletionSynchronously();
                        bw.Handle = bw.Req.Handle;
                    }
                    if (bw.Handle != null) { bw.Handle.Release(); bw.Handle = null; n++; }
                }
                catch (Exception e) { Plugin.Log.LogWarning("[Friendly45] grips: releasing " + bw.Item + ": " + e.Message); }
            }
            borrows.Clear();
            if (Current == this) Current = null;
            Plugin.Log.LogInfo($"[Friendly45] grips: {n} borrowed item prefab(s) released");
        }
    }
}
