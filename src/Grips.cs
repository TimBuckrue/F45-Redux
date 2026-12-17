// F45-Redux: grab points and hand poses for the pickup props (Revision 2.9, notes/DESIGN.md).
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
// rims). 3.1: the grips are built in (the values the user tuned in the headset; the dev-only settings file is gone).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using Footlong;
using Footlong.Content;

using UnityEngine;

namespace F45Redux
{
    /// <summary>one prop's grip, as built from its recipe</summary>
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

    internal enum GripKind { Free, Cylinder, DiscRim, PotRim }

    /// <summary>the authored first pass: which item each prop borrows from and how its geometry is read</summary>
    internal sealed class GripRecipe
    {
        public string Id, Item, GrabPoint, Shape, About;
        public GripKind Kind;
        public int Copies;
        // 3.1: the grab point in the prop's frame (meters), its rotation (Unity Euler degrees), and the axis the copies are
        // turned about: the user's values, tuned in the headset (they equal what the geometry rule computes, Defaults)
        public Vector3 Position, Euler, Axis;
        // 3.1: the disc held from either face (BothFaces); the pots also palmed on their outer wall (Side*: the borrowed
        // item and grab point, SideCopies around the axis)
        public bool BothFaces;
        public string SideItem, SideGrabPoint;
        public int SideCopies;
        public bool Body;      // 4.3: the side grips hold the pot's body (PotBodyGrip; SideCopies per hand), the side item only lends its grip sound
    }

    /// <summary>a prop's geometry from its own mesh (body-local, unscaled), as the grip rules need it</summary>
    internal sealed class PropShape
    {
        public GripKind Kind;
        public float Scale = 1f;
        public Vector3 Axis, Side, Center;
        public float Lo, Hi, Radius, RimTop, RimRadius;
        public float WallA, WallR, WallSlope;      // 3.1 pots: mid-height of the outer wall, its radius there, and its taper (dr/da)
        // 3.3 pots: the outer and inner radius as functions of the height along the axis (one point per vertex ring of the
        // lathe-like mesh, largest and smallest radius there), and the inside floor's height. 3.2 read the taper from thin
        // bands at 30, 50, and 70 % of the height, which on the pots' 204-vertex mesh (rings at the base, the rim band's
        // foot, and its top only) held no vertices, so every band fell back to the largest radius: taper 0
        public readonly List<Vector2> Outer = new List<Vector2>(), Inner = new List<Vector2>();
        public float Floor = float.NaN;

        /// <summary>the outer radius at height a (linear between the vertex rings; clamped at the ends)</summary>
        public float OuterAt(float a) => Interp(Outer, a);
        /// <summary>the inner radius at height a, or -1 below the inside floor or where the mesh has no inner surface</summary>
        public float InnerAt(float a) => Inner.Count == 0 || float.IsNaN(Floor) || a < Floor ? -1f : Interp(Inner, a);

        static float Interp(List<Vector2> p, float a)
        {
            if (p.Count == 0) return 0f;
            if (a <= p[0].x) return p[0].y;
            for (int i = 1; i < p.Count; i++)
                if (a <= p[i].x) { float t = (a - p[i - 1].x) / Mathf.Max(1e-6f, p[i].x - p[i - 1].x); return Mathf.Lerp(p[i - 1].y, p[i].y, t); }
            return p[p.Count - 1].y;
        }

        public string Profile() => "outer " + string.Join(" ", Outer.Select(v => $"({v.x * Scale * 1000f:0}, {v.y * Scale * 1000f:0})").ToArray()) +
                                   "; inner " + string.Join(" ", Inner.Select(v => $"({v.x * Scale * 1000f:0}, {v.y * Scale * 1000f:0})").ToArray()) + " mm (height, radius)";

        public override string ToString() =>
            $"{Kind}, scale {Scale:0.###}, axis {Fmt(Axis)}, center {Fmt(Center)}, along the axis {Lo * Scale:0.####}..{Hi * Scale:0.####} m, radius {Radius * Scale:0.####} m" +
            (Kind == GripKind.DiscRim ? $", top of the widest band {RimTop * Scale:0.####} m" : Kind == GripKind.PotRim ? $", rim top {RimTop * Scale:0.####} m, rim radius {RimRadius * Scale:0.####} m, wall taper {Mathf.Atan(WallSlope) * Mathf.Rad2Deg:0.#} deg; {Profile()}" : "");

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
        public bool BothFaces;
        public Vector3 FaceCenter, FaceNormal;               // the disc's mid-plane (prop frame, meters)
        public GrabPoint SideSource;
        public Vector3 SidePosition;
        public Quaternion SideRotation;
        public int SideCopies;
        public string SideSummary;
        public float SideMul = 1f;           // 3.4: the side grips' GrabPoint.grabDistanceMul (SideMultiplier)
        public Vector3 SideBase;             // 3.5: the side grip's place before the glove fit (FitSideGrips)
        public bool SideBaseSet;
        public Quaternion SideRotBase = Quaternion.identity;   // 3.6: the side grip's rotation before the glove fit
        public bool SideRotBaseSet;
        public string SideMulNote = "";
        public PotBodyGrip.Result Body;      // 4.3: the pot's body grips (null: none)
        public Vector3 BodyOff;              // 4.3: their glove fit, along copy 0's wall normal
    }

    public class F45Grips : MonoBehaviour
    {
        internal static F45Grips Current;

        internal static readonly GripRecipe[] Recipes =
        {
            new GripRecipe { Id = "SodaCanSarge", Kind = GripKind.Cylinder, Item = "LootItem_JuiceGlass", GrabPoint = "_Grab", Shape = "borrowed", Copies = 1, Position = new Vector3(0f, -0.012f, 0f), Euler = new Vector3(-90f, 0f, 0f), Axis = new Vector3(0f, 1f, 0f),
                About = "the can stands on its bottom: y runs up its axis (+y: the can rises in the hand); x and z are across it" },
            new GripRecipe { Id = "ClayPotSmall", Kind = GripKind.PotRim, SideItem = "LootItem_Bowl_Small", SideGrabPoint = "_Grab", SideCopies = PotBodyGrip.Copies, Body = true, Item = "LootItem_Plate_Small", GrabPoint = "_Grab1", Shape = "point", Copies = 8, Position = new Vector3(0.0921f, 0.085f, 0f), Euler = new Vector3(0f, 180f, -150f), Axis = new Vector3(0f, 1f, 0f),
                About = "the pot stands on its base, open side up: y runs up its axis (+y: the pot rises in the hand); x points from its axis out to the grip on the rim (+x: the hand slides toward the inside of the pot)" },
            new GripRecipe { Id = "ClayPotLarge", Kind = GripKind.PotRim, SideItem = "LootItem_Bowl_Large", SideGrabPoint = "_Grab", SideCopies = PotBodyGrip.Copies, Body = true, Item = "LootItem_Plate_Small", GrabPoint = "_Grab1", Shape = "point", Copies = 8, Position = new Vector3(0.1518f, 0.145f, 0f), Euler = new Vector3(0f, 180f, -150f), Axis = new Vector3(0f, 1f, 0f),
                About = "the pot stands on its base, open side up: y runs up its axis (+y: the pot rises in the hand); x points from its axis out to the grip on the rim (+x: the hand slides toward the inside of the pot)" },
            new GripRecipe { Id = "ClayPigeonSmall", Kind = GripKind.DiscRim, Item = "LootItem_Plate_Small", GrabPoint = "_Grab1", Shape = "point", Copies = 8, Position = new Vector3(0.05f, 0.0002f, 0f), Euler = new Vector3(0f, 0f, 120f), Axis = new Vector3(0f, 1f, 0f),
                About = "the pigeon lies dome up: y is its axis (+y: it rises in the hand, toward the thumb side); x points from its center out to the grip on the edge (+x: the edge goes deeper into the hand)" },
            new GripRecipe { Id = "ClayPigeonLarge", Kind = GripKind.DiscRim, Item = "LootItem_Plate_Large", GrabPoint = "_Grab1", Shape = "point", Copies = 8, Position = new Vector3(0.1325f, -0.0033f, 0f), Euler = new Vector3(0f, 0f, 120f), Axis = new Vector3(0f, 1f, 0f),
                About = "the pigeon lies dome up: y is its axis (+y: it rises in the hand, toward the thumb side); x points from its center out to the grip on the edge (+x: the edge goes deeper into the hand)" },
            new GripRecipe { Id = "SteelPlate10InchRound", Kind = GripKind.DiscRim, BothFaces = true, Item = "LootItem_Plate_Large", GrabPoint = "_Grab1", Shape = "point", Copies = 8, Position = new Vector3(0.122f, 0f, 0.0075f), Euler = new Vector3(90f, -120f, 0f), Axis = new Vector3(0f, 0f, 1f),
                About = "z is the plate's axis (its face; +z: the plate moves toward the thumb side); x points from its center out to the grip on the edge (+x: the edge goes deeper into the hand)" },
        };

        float nextPoll;
        bool firstDone;
        LevelBuilder b;
        readonly Dictionary<string, PropShape> shapes = new Dictionary<string, PropShape>();
        readonly Dictionary<string, GripBorrow> borrows = new Dictionary<string, GripBorrow>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, GripSetting> inUse = new Dictionary<string, GripSetting>();
        readonly HashSet<string> waiting = new HashSet<string>();                         // ids waiting for an item to load
        readonly List<F45Grabbable> registered = new List<F45Grabbable>();
        readonly HashSet<F45Grabbable> pending = new HashSet<F45Grabbable>();
        internal int Applied, Rejected;
        internal readonly List<string> Events = new List<string>();
        static readonly Dictionary<string, ItemDef> itemDefs = new Dictionary<string, ItemDef>(StringComparer.OrdinalIgnoreCase);

        internal bool Ready => firstDone && borrows.Values.All(x => x.Done);
        internal IReadOnlyDictionary<string, GripSetting> Settings => inUse;
        internal IReadOnlyDictionary<string, PropShape> Shapes => shapes;

        void Note(string s)
        {
            Events.Add(s);
            if (Events.Count > 200) Events.RemoveAt(0);
            Plugin.Log.LogInfo("[F45] grips: " + s);
        }

        // ------------------------------------------------------------------------------------------------ setup
        /// <summary>bin: the whole meshes.bin (a level), or null for 4.2's Thing Flinger kit, whose meshes are read one by
        /// one (LevelBuilder.MeshBlob). expect: prop ids whose grips are made now although none of them exists yet (the
        /// kit's clay pigeons, made only when the thrower throws them)</summary>
        internal static void Setup(LevelBuilder b, SceneData data, byte[] bin, IEnumerable<string> expect = null)
        {
            var g = b.gameObject.AddComponent<F45Grips>();
            Current = g;
            if (expect != null) foreach (var id in expect) g.expected.Add(id);
            try { g.Init(b, data, bin); }
            catch (Exception e) { Plugin.Log.LogError("[F45] grips: " + e); }
        }

        readonly HashSet<string> expected = new HashSet<string>();

        void Init(LevelBuilder lb, SceneData data, byte[] bin)
        {
            b = lb;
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
                    byte[] buf = bin; long start = m.off;
                    if (buf == null) { buf = b.MeshBlob(ri.mesh); start = 0; }
                    if (buf == null) continue;
                    for (int i = 0; i < m.v; i++)
                    {
                        long o = start + 12L * i;
                        if (o + 12 > buf.Length) break;
                        pts.Add(new Vector3(BitConverter.ToSingle(buf, (int)o), BitConverter.ToSingle(buf, (int)o + 4), BitConverter.ToSingle(buf, (int)o + 8)));
                    }
                }
                if (pts.Count < 4) { Note($"{r.Id}: no mesh to measure; free hold"); continue; }
                var s = Measure(r.Kind, pts, body?.scale != null && body.scale.Length > 0 ? body.scale[0] : 1f);
                shapes[r.Id] = s;
                Note($"{r.Id}: shape {s}");
            }
            foreach (var id in Ids()) { var e = EntryFor(id); if (e != null && !string.IsNullOrEmpty(e.item)) StartBorrow(e.item); var rc = RecipeOf(id); if (rc?.SideItem != null) StartBorrow(rc.SideItem); }
            Note($"built-in grips for {Recipes.Length} prop kinds; {registered.Count} pickup props");
        }

        /// <summary>the prop ids this level has grabbable props of (with a recipe or a user entry)</summary>
        IEnumerable<string> Ids()
        {
            var have = new HashSet<string>(registered.Where(g => g != null && g.PropId != null).Select(g => g.PropId));
            have.UnionWith(expected);
            return have.Where(id => Recipes.Any(r => r.Id == id));
        }

        internal void Register(F45Grabbable g)
        {
            if (g == null || registered.Contains(g)) return;
            registered.Add(g);
            F45Shading.TagProps(g.gameObject);   // 3.8.11: also props made after the level was built
            if (firstDone && g.PropId != null && inUse.ContainsKey(g.PropId)) Attach(g);
        }

        static GripRecipe RecipeOf(string id) => Recipes.FirstOrDefault(r => r.Id == id);

        /// <summary>how many grab points a recipe puts on its prop</summary>
        internal static int GripCount(GripRecipe r) => r.Copies * (r.BothFaces ? 2 : 1) + (r.SideItem != null ? r.SideCopies * (r.Body ? 2 : 1) : 0);

        /// <summary>the built-in grip of a prop (its recipe)</summary>
        GripEntry EntryFor(string id)
        {
            var r = RecipeOf(id);
            if (r == null) return null;
            return new GripEntry
            {
                enabled = true, item = r.Item, grabPoint = r.GrabPoint, shape = r.Shape ?? "point",
                position = new[] { r.Position.x, r.Position.y, r.Position.z }, rotation = new[] { r.Euler.x, r.Euler.y, r.Euler.z },
                axis = new[] { r.Axis.x, r.Axis.y, r.Axis.z }, copies = r.Copies, move = null, turn = null,
            };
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
                // 3.3: the profile from the vertex rings (heights within 1 % of the height are one ring). The outer surface
                // is the upper convex hull of the rings' largest radii (a ring that lies inside it, such as the inside
                // floor's edge, is part of the inner surface); a ring on the hull with a second, smaller nonzero radius has
                // that as its inner surface; the lowest inner ring is the inside floor
                float tol = 0.01f * (hi - lo), gap = 0.02f * rad;
                var rings = new List<(float a, float rmax, List<float> rs)>();
                foreach (var x in along.OrderBy(x => x.a))
                {
                    if (rings.Count == 0 || x.a - rings[rings.Count - 1].a > tol) rings.Add((x.a, x.r, new List<float> { x.r }));
                    else { var last = rings[rings.Count - 1]; last.rs.Add(x.r); rings[rings.Count - 1] = (last.a, Mathf.Max(last.rmax, x.r), last.rs); }
                }
                var hull = new List<Vector2>();
                foreach (var g in rings)
                {
                    var p = new Vector2(g.a, g.rmax);
                    while (hull.Count >= 2)
                    {
                        Vector2 p1 = hull[hull.Count - 2], p2 = hull[hull.Count - 1];
                        if ((p2.x - p1.x) * (p.y - p1.y) - (p2.y - p1.y) * (p.x - p1.x) >= 0f) hull.RemoveAt(hull.Count - 1); else break;
                    }
                    hull.Add(p);
                }
                s.Outer.AddRange(hull);
                foreach (var g in rings)
                {
                    float inner = g.rmax < s.OuterAt(g.a) - gap ? g.rmax : g.rs.Where(r => r > gap && r < g.rmax - gap).DefaultIfEmpty(-1f).Min();
                    if (inner > 0f) { s.Inner.Add(new Vector2(g.a, inner)); if (float.IsNaN(s.Floor)) s.Floor = g.a; }
                }
                // the outer wall below the rim band: the rim band is the top run of rings at the rim's radius; the wall is
                // the cone from the base to the band's foot, measured at its mid-height
                float footA = hi;
                for (int i = s.Outer.Count - 1; i >= 0 && s.Outer[i].y >= s.RimRadius * 0.985f; i--) footA = s.Outer[i].x;
                if (footA - lo < 0.2f * (hi - lo)) footA = hi;          // no band: the wall runs to the top
                float b0 = s.OuterAt(lo), b1 = s.OuterAt(footA);
                s.WallSlope = footA > lo ? (b1 - b0) / (footA - lo) : 0f;
                s.WallA = lo + 0.5f * (footA - lo);
                s.WallR = s.OuterAt(s.WallA);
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

        /// <summary>3.3: a pot palmed from its side, with the bowl's own hold moved from the bowl's rim to the pot's rim.
        /// What the bowl's pose is (read from its HandPoseAsset bones, LootItem_Bowl_Small/Large, DESIGN.md 3.3): the hand
        /// comes from outside, its four fingers wrap the bowl's outer wall below the rim, and the thumb reaches over the rim
        /// to the inside; the "palm" point the game holds by (GetPalmHoldPose) is the grip's center, inside the wall. It is
        /// neither a hand under the bowl nor a palm flat on a wall, so 3.2's placement (that point put 5 mm outside the pot's
        /// wall at mid-height) pushed the thumb into the wall and left the fingers off it. Both items have a vertical rim
        /// band (the bowl 23 mm, the pots 50 mm tall), so the hold keeps its exact relation to the rim's outer top edge:
        /// the bowl's edge goes to the pot's edge, the bowl's up to the pot's axis, the bowl's outward direction (from its
        /// axis toward the hand) to the pot's</summary>
        internal static bool SideGrip(PropShape s, GripBorrow bw, GrabPoint src, out Vector3 pos, out Quaternion rot, out string how)
        {
            pos = Vector3.zero; rot = Quaternion.identity;
            var root = bw.Prefab.transform;
            var gp = root.InverseTransformPoint(src.transform.position);
            var gr = Quaternion.Inverse(root.rotation) * src.transform.rotation;
            var hp = src.GetPalmHoldPose(Footlong.Input.XRHand.Right);
            var P = gp + gr * hp.position;                       // the right palm in the item's frame
            var bb = bw.Bounds; var c = bb.center; var Yi = Vector3.up;
            var radial = P - c; radial -= Vector3.Dot(radial, Yi) * Yi;
            float Rb = Mathf.Max(bb.extents.x, bb.extents.z);
            if (radial.magnitude < 0.01f) { how = $"the item's palm is {radial.magnitude * 1000f:0} mm from its axis: no side hold to copy"; return false; }
            // 3.6: the outward direction is taken in the grab point's own mirror plane (its local y-z plane, which holds the
            // bowl's axis): the left hand's pose is the right's mirror image through that plane, so with that plane put on
            // the pot's radial plane both hands sit alike on the pot. 3.3-3.5 took the direction toward the right palm,
            // 16 degrees off that plane, and the left hand then sat about 3.5 mm closer to the axis than the right
            var mir = gr * Vector3.right; mir -= Vector3.Dot(mir, Yi) * Yi;
            var ui = radial.normalized;
            if (mir.sqrMagnitude > 1e-6f)
            {
                mir.Normalize();
                var inPlane = radial - Vector3.Dot(radial, mir) * mir;
                if (inPlane.sqrMagnitude > 1e-6f) ui = inPlane.normalized;
            }
            float S = s.Scale; Vector3 Y = s.Axis, U = s.Side;
            var edgeItem = new Vector3(c.x, bb.max.y, c.z) + ui * Rb;              // the bowl's rim, outer top edge
            var edgePot = S * (s.Center + s.RimTop * Y + s.RimRadius * U);         // the pot's
            var R = Quaternion.LookRotation(Vector3.Cross(U, Y), Y) * Quaternion.Inverse(Quaternion.LookRotation(Vector3.Cross(ui, Yi), Yi));
            pos = edgePot + R * (gp - edgeItem);
            rot = R * gr;
            // the hand as the pose draws it, in the pot's frame: the deepest bone inside the pot's shell (wall, base)
            var (depth, bone, fingersOut, thumbIn) = PoseCheck(s, src, pos, rot);
            var dEdge = P - edgeItem;
            how = $"the bowl's hold at the pot's rim (the hand on the outer wall below the rim, the thumb over it): palm point {-Vector3.Dot(dEdge, ui) * 1000f:0} mm in from the rim's outer edge and {-dEdge.y * 1000f:0} mm below its top, as on the bowl " +
                  $"({Rb * 2000f:0} mm across, {bb.size.y * 1000f:0} mm tall); pot wall taper {Mathf.Atan(s.WallSlope) * Mathf.Rad2Deg:0.#} deg; " +
                  $"the pose's right hand on the pot: deepest bone center {depth * 1000f:0} mm inside the pot's shell ({bone}), fingertips {fingersOut} outside the wall, thumb tip {thumbIn}";
            return true;
        }

        internal static string BoneName(int i) => i >= 0 && i < BoneNames.Length ? BoneNames[i] : "bone " + i;

        /// <summary>which surface of the pot's shell a point inside it is nearest: the rim's top, the outer wall, the inner
        /// wall, or the base</summary>
        internal static string ShellWhere(PropShape s, Vector3 p)
        {
            var d = p / s.Scale - s.Center;
            float a = Vector3.Dot(d, s.Axis), r = (d - a * s.Axis).magnitude;
            float outer = s.OuterAt(a) - r, inner = s.InnerAt(a) >= 0f ? r - s.InnerAt(a) : float.MaxValue, top = s.Hi - a, bottom = a - s.Lo;
            float m = Mathf.Min(Mathf.Min(outer, inner), Mathf.Min(top, bottom));
            return m == top ? "under the rim's top" : m == outer ? "inside the outer wall" : m == inner ? "inside the inner wall" : "in the base";
        }

        static readonly int[] BoneParent = { 1, -1, 1, 2, 3, 4, 1, 6, 7, 8, 9, 1, 11, 12, 13, 14, 1, 16, 17, 18, 19, 1, 21, 22, 23, 24 };
        static readonly string[] BoneNames = { "palm", "wrist", "thumb metacarpal", "thumb proximal", "thumb distal", "thumb tip", "index metacarpal", "index proximal", "index intermediate", "index distal", "index tip",
            "middle metacarpal", "middle proximal", "middle intermediate", "middle distal", "middle tip", "ring metacarpal", "ring proximal", "ring intermediate", "ring distal", "ring tip",
            "little metacarpal", "little proximal", "little intermediate", "little distal", "little tip" };

        /// <summary>the 26 bones of a grab point's hand pose in the grab point's frame, placed as the game holds it (the
        /// pose's palm at GetPalmHoldPose); null when the pose has no bone data</summary>
        internal static Vector3[] PoseBones(GrabPoint src, Footlong.Input.XRHand hand)
        {
            var pose = src.mainPose != null ? src.mainPose.GetHandPose(hand) : null;
            if (pose == null || pose.bonePositions == null || pose.boneRotations == null || pose.bonePositions.Length < 26 || pose.boneRotations.Length < 26) return null;
            var wp = new Vector3[26]; var wq = new Quaternion[26]; var done = new bool[26];
            void World(int i)
            {
                if (done[i]) return;
                int p = BoneParent[i];
                if (p < 0) { wp[i] = pose.bonePositions[i]; wq[i] = pose.boneRotations[i]; }
                else { World(p); wp[i] = wp[p] + wq[p] * pose.bonePositions[i]; wq[i] = wq[p] * pose.boneRotations[i]; }
                done[i] = true;
            }
            for (int i = 0; i < 26; i++) World(i);
            Vector3 palmP = pose.GetPalmPosition(); Quaternion palmQ = pose.GetPalmRotation();
            var hp = src.GetPalmHoldPose(hand);
            var outp = new Vector3[26];
            for (int i = 0; i < 26; i++) outp[i] = hp.position + hp.rotation * (Quaternion.Inverse(palmQ) * (wp[i] - palmP));
            return outp;
        }

        /// <summary>how far a point (the pot's frame, meters) is inside the pot's shell (0 outside it)</summary>
        internal static float ShellDepth(PropShape s, Vector3 p, float margin = 0f)
        {
            var d = p / s.Scale - s.Center;
            float m = margin / s.Scale;
            float a = Vector3.Dot(d, s.Axis);
            if (a < s.Lo - m || a > s.Hi + m) return 0f;
            float r = (d - a * s.Axis).magnitude, outer = s.OuterAt(a) + m;
            if (r >= outer) return 0f;
            float inner = s.InnerAt(a);
            if (inner >= 0f) inner = Mathf.Max(0f, inner - m);
            float depth = inner < 0f ? Mathf.Min(outer - r, a - s.Lo + m) : r <= inner ? 0f : Mathf.Min(Mathf.Min(outer - r, r - inner), s.Hi + m - a);
            return Mathf.Max(0f, depth) * s.Scale;
        }

        /// <summary>the right hand's pose bones on the prop for a grab point at (pos, rot): the deepest inside the shell, and
        /// where the fingertips and the thumb tip are</summary>
        internal static (float depth, string bone, string fingersOut, string thumbIn) PoseCheck(PropShape s, GrabPoint src, Vector3 pos, Quaternion rot)
        {
            var bones = PoseBones(src, Footlong.Input.XRHand.Right);
            if (bones == null) return (0f, "no bone data", "?", "?");
            float worst = 0f; string which = "none";
            for (int i = 0; i < 26; i++)
            {
                float dd = ShellDepth(s, pos + rot * bones[i]);
                if (dd > worst) { worst = dd; which = BoneNames[i]; }
            }
            string Gap(int i)
            {
                var p = (pos + rot * bones[i]) / s.Scale - s.Center;
                float a = Vector3.Dot(p, s.Axis), r = (p - a * s.Axis).magnitude;
                return $"{(r - s.OuterAt(a)) * s.Scale * 1000f:0}";
            }
            string fingers = string.Join("/", new[] { 10, 15, 20, 25 }.Select(Gap).ToArray()) + " mm";
            var tp = (pos + rot * bones[5]) / s.Scale - s.Center;
            float ta = Vector3.Dot(tp, s.Axis), tr = (tp - ta * s.Axis).magnitude, ti = s.InnerAt(ta);
            string thumb = ta > s.Hi ? $"{(ta - s.Hi) * s.Scale * 1000f:0} mm above the rim" : ti > 0f && tr < ti ? $"inside the pot, {(ti - tr) * s.Scale * 1000f:0} mm from its inner wall" : $"{(tr - s.OuterAt(ta)) * s.Scale * 1000f:0} mm from the outer wall";
            return (worst, which, fingers, thumb);
        }

        // ------------------------------------------------------------------------------------------------ side grips: the game's choice
        // 3.4: the game scores a grab point by the distance from the hand's hover point to the grab point's own position
        // (a point shape: its transform), times up to 1.25 for the palm's rotation, times GrabPoint.grabDistanceMul
        // (InteractionHand.GetBestGrabPoint, GrabPoint.GetNearestDistance), and takes the smallest. A rim grip's position
        // (the plate's edge grab point) is a few centimeters from the hand that holds it; a side grip's (the bowl's grab
        // point, at the bowl's bottom center) is 49 mm from the small pot's hand and 86 mm from the large pot's. So with
        // the hand in a side grip's pose on the large pot, the rim grip above it (58 mm away) won every time (3.3's run,
        // 16 of 16). The side grips get a distance multiplier that makes each grip win when the hand is in its own pose,
        // for both hands, with the most margin both ways: the geometric middle of the interval the game's own scoring
        // allows (computed here from the poses, with the hand's hover point where the hand has it).
        internal static readonly Vector3[] HoverOffset = new Vector3[2];      // the hover point in the unanimated palm's frame (right, left)
        internal static readonly bool[] HoverKnown = new bool[2];

        static float Score(Vector3 hover, Quaternion palm, Vector3 gpPos, Quaternion gpRot, GrabPoint src, Footlong.Input.XRHand hand)
        {
            var pose = src.mainPose != null ? src.mainPose.GetHandPose(hand) : null;
            float f = 1f;
            if (pose != null)
            {
                float c = Mathf.Abs(Quaternion.Dot(palm, gpRot * pose.GetPalmRotation()));
                float ang = c >= 0.999999f ? 0f : 2f * Mathf.Acos(Mathf.Min(1f, c)) * Mathf.Rad2Deg;
                f = 1f + 0.25f * Mathf.Clamp01(ang / 180f);
            }
            return (hover - gpPos).magnitude * f;
        }

        internal static void SideMultiplier(GripSetting st)
        {
            st.SideMul = 1f;
            if (st.SideSource == null || st.Source == null) { st.SideMulNote = ""; return; }
            // 4.3: the body grips sit where the hand's hover point is while it holds the pot, 10 cm or more from the rim
            // grips: no multiplier (PotBodyGrip)
            if (st.Body != null) { st.SideMulNote = "body grips: no distance multiplier"; return; }
            var rims = new List<(Vector3 p, Quaternion q)>(); var sides = new List<(Vector3 p, Quaternion q)>();
            for (int k = 0; k < st.Copies; k++) { var a = Quaternion.AngleAxis(360f * k / st.Copies, st.Axis); rims.Add((a * st.Position, a * st.Rotation)); }
            for (int k = 0; k < st.SideCopies; k++) { var a = Quaternion.AngleAxis(360f * k / st.SideCopies, st.Axis); sides.Add((a * st.SidePosition, a * st.SideRotation)); }
            float mMin = 0f, mMax = float.MaxValue;
            var hands = new[] { Footlong.Input.XRHand.Right, Footlong.Input.XRHand.Left };
            for (int hi = 0; hi < 2; hi++)
            {
                var hand = hands[hi];
                var d = HoverKnown[hi] ? HoverOffset[hi] : Vector3.zero;
                var hpR = st.Source.GetPalmHoldPose(hand); var hpS = st.SideSource.GetPalmHoldPose(hand);
                // the hand in side grip k's pose: side k (times m) must beat every rim grip
                foreach (var sg in sides)
                {
                    var palm = sg.q * hpS.rotation; var hover = sg.p + sg.q * hpS.position + palm * d;
                    float self = Score(hover, palm, sg.p, sg.q, st.SideSource, hand);
                    float rim = rims.Min(r => Score(hover, palm, r.p, r.q, st.Source, hand));
                    if (self > 1e-5f) mMax = Mathf.Min(mMax, rim / self);
                }
                // the hand in rim grip k's pose: rim k must beat every side grip (times m)
                foreach (var rg in rims)
                {
                    var palm = rg.q * hpR.rotation; var hover = rg.p + rg.q * hpR.position + palm * d;
                    float self = Score(hover, palm, rg.p, rg.q, st.Source, hand);
                    float side = sides.Min(s => Score(hover, palm, s.p, s.q, st.SideSource, hand));
                    if (side > 1e-5f) mMin = Mathf.Max(mMin, self / side);
                }
            }
            string hov = $"hover point {(HoverKnown[0] ? PropShape.Fmt(HoverOffset[0]) : "unknown (0)")} / {(HoverKnown[1] ? PropShape.Fmt(HoverOffset[1]) : "unknown (0)")} m from the palms";
            if (mMin < mMax)
            {
                st.SideMul = Mathf.Clamp(Mathf.Sqrt(Mathf.Max(mMin, 1e-3f) * mMax), 0.05f, 1f);
                st.SideMulNote = $"side grips' distance multiplier {st.SideMul:0.###} (the game's scoring allows {mMin:0.###} to {mMax:0.###}; {hov})";
            }
            else st.SideMulNote = $"side grips' distance multiplier 1: no value lets both grips win in their own poses ({mMin:0.###} to {mMax:0.###}; {hov})";
        }

        /// <summary>the hover point in each hand's unanimated palm frame, once the hands are live; when it changes, the
        /// side grips' multipliers are computed again and set on the grab points</summary>
        void TrackHover()
        {
            var p = Singleton<Player>.I;
            if (p == null) return;
            bool changed = false;
            var hs = new[] { p.RightInteractionHand, p.LeftInteractionHand };
            for (int i = 0; i < 2; i++)
            {
                var h = hs[i];
                if (h == null || h.animator == null) continue;
                var q = h.animator.GetUnanimatedPalmRotation();
                float n = Mathf.Sqrt(q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w);
                if (Mathf.Abs(n - 1f) > 0.01f) continue;
                var d = Quaternion.Inverse(q) * (h.HoverPosition - h.animator.GetUnanimatedPalmPosition());
                if (d.magnitude > 0.25f) continue;
                if (!HoverKnown[i] || (d - HoverOffset[i]).magnitude > 0.005f) { HoverOffset[i] = d; HoverKnown[i] = true; changed = true; }
            }
            if (!changed) return;
            foreach (var kv in inUse)
            {
                var st = kv.Value;
                if (st.SideSource == null) continue;
                float before = st.SideMul;
                SideMultiplier(st);
                int n = 0;
                foreach (var g in registered)
                    if (g != null && g.PropId == kv.Key)
                        foreach (var gp in g.GripPoints) if (gp != null && gp.name.StartsWith("F45 grip side", StringComparison.Ordinal)) { gp.grabDistanceMul = st.SideMul; n++; }
                Note($"{kv.Key}: the hands' hover points are known now: {st.SideMulNote} (was {before:0.###}); set on {n} side grab point(s)");
            }
        }

        // ------------------------------------------------------------------------------------------------ side grips: the glove's skin
        // 3.5: the side grip's place checked against the glove the player wears, not only its bone centers: the glove's
        // skinned mesh is posed with the side grip's hand pose (its bones set to the pose, baked, put back at once), each
        // vertex taken into the pot's frame, and its depth inside the pot's shell (wall, rim, base) measured. 3.4's
        // picture showed the small pot's thumb tip in the rim's inner edge while every bone center was clear. When the
        // skin goes in more than 1 mm, the grips move by the smallest offset (up along the axis 0-15 mm, in or out 0-10 mm)
        // that clears both hands; logged. Done once per glove (again when the player changes gloves).
        object fittedGloves;
        readonly Dictionary<string, (Vector3 off, float ang)> sideFit = new Dictionary<string, (Vector3 off, float ang)>();
        internal static readonly Dictionary<string, string> SkinNotes = new Dictionary<string, string>();

        /// <summary>the glove's skin (its vertices) and its 26 bones, posed with the grab point's hand pose, in the pose's
        /// space (the grab point's frame); the glove's own bones are set, baked, and put back at once</summary>
        static (List<Vector3> skin, Vector3[] bones) SkinInPose(Gloves gl, Footlong.Input.XRHand hand, GrabPoint src)
        {
            var pose = src.mainPose != null ? src.mainPose.GetHandPose(hand) : null;
            var bones = gl.GetBones(hand);
            var root = gl.GetRoot(hand);
            if (pose == null || bones == null || bones.Length < 26 || root == null || pose.bonePositions == null || pose.bonePositions.Length < 26) return (null, null);
            if (bones[1] == null || bones[1].parent == null) return (null, null);
            var lp = new Vector3[26]; var lq = new Quaternion[26];
            for (int i = 0; i < 26; i++) { if (bones[i] == null) return (null, null); lp[i] = bones[i].localPosition; lq[i] = bones[i].localRotation; }
            var mesh = new Mesh();
            var outp = new List<Vector3>(); var bp = new Vector3[26];
            try
            {
                for (int i = 0; i < 26; i++) bones[i].SetLocalPositionAndRotation(pose.bonePositions[i], pose.boneRotations[i]);
                var space = bones[1].parent;
                for (int i = 0; i < 26; i++) bp[i] = space.InverseTransformPoint(bones[i].position);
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
            return (outp.Count > 0 ? outp : null, bp);
        }

        /// <summary>3.5-3.6: the side grips fitted to the glove the player wears. The skin of both hands, posed on side grip 0,
        /// is measured against the pot's shell; when it goes in more than 1 mm, the grip is moved by the smallest change that
        /// brings it least deep: up along the axis (0-15 mm), out or in (10 mm either way), and (3.6) turned about the rim's
        /// tangent through the rim's outer top edge (12 degrees either way: the hand straddles the rim, thumb inside and
        /// fingers outside, and where the pot's rim is thicker than the bowl's no shift clears both sides). Ranked by depth,
        /// then by the size of the change (1 degree counted as 1 mm). Logged with where on the hand and the pot the
        /// deepest point is.</summary>
        void FitSideGrips()
        {
            var p = Singleton<Player>.I;
            if (p == null || p.RightInteractionHand == null || p.LeftInteractionHand == null) return;
            var gl = p.RightInteractionHand.animator != null ? p.RightInteractionHand.animator.WearingGloves : null;
            if (gl == null || ReferenceEquals(gl, fittedGloves)) return;
            fittedGloves = gl;
            foreach (var kv in inUse)
            {
                var st = kv.Value;
                if (st.SideSource == null || !shapes.TryGetValue(kv.Key, out var shape)) continue;
                if (st.Body != null)
                {
                    // 4.3: the body grips: moved along the wall's normal only (PotBodyGrip.Fit)
                    try
                    {
                        var (off, bnote) = PotBodyGrip.Fit(gl, st, shape);
                        st.BodyOff = off; sideFit[kv.Key] = (off, 0f);
                        int nb = PotBodyGrip.Reposition(registered, kv.Key, st);
                        SkinNotes[kv.Key] = bnote;
                        Note($"{kv.Key}: {bnote}; set on {nb} body grab point(s)");
                    }
                    catch (Exception e) { Note($"{kv.Key}: fitting the body grips to the glove: {e.Message}"); }
                    continue;
                }
                try
                {
                    var R = SkinInPose(gl, Footlong.Input.XRHand.Right, st.SideSource);
                    var L = SkinInPose(gl, Footlong.Input.XRHand.Left, st.SideSource);
                    if (R.skin == null || L.skin == null) { Note($"{kv.Key}: the glove's skin could not be posed; side grips left as they are"); continue; }
                    var skin = new[] { R.skin, L.skin }; var bones = new[] { R.bones, L.bones };
                    var basePos = st.SideBase; var baseRot = st.SideRotBaseSet ? st.SideRotBase : st.SideRotation;
                    if (!st.SideRotBaseSet) { st.SideRotBase = baseRot; st.SideRotBaseSet = true; }
                    var U = basePos - Vector3.Dot(basePos, st.Axis) * st.Axis; U = U.sqrMagnitude > 1e-8f ? U.normalized : shape.Side;
                    var T = Vector3.Cross(st.Axis, U).normalized;                       // the rim's tangent at the grip
                    var E = shape.Scale * (shape.Center + shape.RimTop * shape.Axis + shape.RimRadius * U);   // the rim's outer top edge
                    // the skin that can reach the shell within the changes tried
                    var near = new[] { new List<(Vector3 q, int v)>(), new List<(Vector3 q, int v)>() };
                    for (int h = 0; h < 2; h++)
                        for (int i = 0; i < skin[h].Count; i++) { var q = basePos + baseRot * skin[h][i]; if (ShellDepth(shape, q, 0.045f) > 0f) near[h].Add((q, i)); }
                    // the search reads every third vertex (about 1 cm apart; under a second at load), the results all of them
                    float Depth(Vector3 off, float ang, out int hand, out Vector3 atQ, out int atV, int stride = 1)
                    {
                        float worst = 0f; hand = -1; atQ = Vector3.zero; atV = -1;
                        var tilt = Quaternion.AngleAxis(ang, T);
                        for (int h = 0; h < 2; h++)
                            for (int j = 0; j < near[h].Count; j += stride)
                            {
                                var (q, v) = near[h][j];
                                var w = E + tilt * (q + off - E);
                                float d = ShellDepth(shape, w);
                                if (d > worst) { worst = d; hand = h; atQ = w; atV = v; }
                            }
                        return worst;
                    }
                    string Where(int h, Vector3 q, int v)
                    {
                        if (h < 0) return "nowhere";
                        var pv = skin[h][v]; int nb = 0; float bd = float.MaxValue;
                        for (int i = 0; i < 26; i++) { float dd = (bones[h][i] - pv).sqrMagnitude; if (dd < bd) { bd = dd; nb = i; } }
                        return $"{(h == 0 ? "right" : "left")} hand, near its {BoneName(nb)}, {ShellWhere(shape, q)}";
                    }
                    float d0 = Depth(Vector3.zero, 0f, out var h0, out var q0, out var v0);
                    string w0 = Where(h0, q0, v0);
                    float bestD = Depth(Vector3.zero, 0f, out _, out _, out _, 3), bestCost = 0f, bestAng = 0f; var bestOff = Vector3.zero;
                    if (d0 > 0.001f)
                    {
                        // coarse grid, then a finer one around the best
                        void Try(float lift, float rad, float ang)
                        {
                            var off = st.Axis * lift + U * rad;
                            float cost = off.magnitude * 1000f + Mathf.Abs(ang);
                            float d = Depth(off, ang, out _, out _, out _, 3);
                            // the shallowest wins; within 0.3 mm of it, the smaller change
                            if (d < bestD - 0.0003f || (Mathf.Abs(d - bestD) <= 0.0003f && cost < bestCost)) { bestD = d; bestCost = cost; bestOff = off; bestAng = ang; }
                        }
                        bestCost = 0f;
                        for (float ang = -12f; ang <= 12.01f; ang += 4f)
                            for (float lift = 0f; lift <= 0.0151f; lift += 0.003f)
                                for (float rad = -0.010f; rad <= 0.0101f; rad += 0.004f)
                                    Try(lift, rad, ang);
                        var c = bestOff; float ca = bestAng;
                        for (float da = -2f; da <= 2.01f; da += 1f)
                            for (float dl = -0.0015f; dl <= 0.00151f; dl += 0.0015f)
                                for (float dr = -0.002f; dr <= 0.00201f; dr += 0.002f)
                                {
                                    float lift = Vector3.Dot(c, st.Axis) + dl, rad = Vector3.Dot(c, U) + dr, ang = ca + da;
                                    if (lift < 0f || lift > 0.015f || Mathf.Abs(rad) > 0.010f || Mathf.Abs(ang) > 12f) continue;
                                    Try(lift, rad, ang);
                                }
                    }
                    bestD = Depth(bestOff, bestAng, out var h1, out var q1, out var v1);
                    var tiltBest = Quaternion.AngleAxis(bestAng, T);
                    st.SidePosition = E + tiltBest * (basePos + bestOff - E);
                    st.SideRotation = tiltBest * baseRot;
                    sideFit[kv.Key] = (bestOff, bestAng);
                    SideMultiplier(st);
                    int n = 0;
                    foreach (var g in registered)
                    {
                        if (g == null || g.PropId != kv.Key) continue;
                        float S = Mathf.Abs(g.transform.lossyScale.x) > 1e-4f ? g.transform.lossyScale.x : 1f;
                        foreach (var gp in g.GripPoints)
                        {
                            if (gp == null || !gp.name.StartsWith("F45 grip side ", StringComparison.Ordinal)) continue;
                            if (!int.TryParse(gp.name.Substring("F45 grip side ".Length), out var k)) continue;
                            var around = Quaternion.AngleAxis(360f * k / st.SideCopies, st.Axis);
                            gp.transform.localPosition = around * st.SidePosition / S;
                            gp.transform.localRotation = around * st.SideRotation;
                            gp.grabDistanceMul = st.SideMul;
                            n++;
                        }
                    }
                    bool moved = bestOff != Vector3.zero || bestAng != 0f;
                    string note = $"glove skin ({skin[0].Count}/{skin[1].Count} vertices) on side grip 0: deepest {d0 * 1000f:0.0} mm inside the pot's shell ({w0})" +
                                  (!moved ? (d0 > 0.001f ? "; no change within 15 mm up, 10 mm in or out, and 12 degrees about the rim makes it shallower: left as it is" : "; clear") :
                                   $"; side grips moved {Vector3.Dot(bestOff, st.Axis) * 1000f:0.#} mm up, {Vector3.Dot(bestOff, U) * 1000f:0.#} mm out, turned {bestAng:0} degrees about the rim's tangent (positive: fingers {(Vector3.Dot(Quaternion.AngleAxis(1f, T) * (-st.Axis), U) > 0f ? "out" : "in")}): deepest now {bestD * 1000f:0.0} mm ({Where(h1, q1, v1)})") +
                                  $"; {st.SideMulNote}";
                    SkinNotes[kv.Key] = note;
                    Note($"{kv.Key}: {note}; set on {n} side grab point(s)");
                }
                catch (Exception e) { Note($"{kv.Key}: fitting the side grips to the glove: {e.Message}"); }
            }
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
            string how = "built in";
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
            var rec = RecipeOf(id);
            if (rec != null && rec.BothFaces && shape != null) { st.BothFaces = true; st.FaceCenter = shape.Scale * shape.Center; st.FaceNormal = shape.Axis; }
            if (rec != null && rec.SideItem != null && shape != null && shape.Kind == GripKind.PotRim)
            {
                var sbw = StartBorrow(rec.SideItem);
                if (!sbw.Done) { why = "waiting"; return false; }
                var ssrc = sbw.Error == null ? sbw.Find(rec.SideGrabPoint) : null;
                string shw = null;
                PotBodyGrip.Result body = null;
                if (ssrc != null && rec.Body && (body = PotBodyGrip.Build(shape, id)) != null)
                {
                    // 4.3: the pot held by its body (the side item only lends its grip sound)
                    st.SideSource = ssrc; st.Body = body; st.SideCopies = rec.SideCopies;
                    st.BodyOff = sideFit.TryGetValue(id, out var bfit) ? bfit.off : Vector3.zero;
                    SideMultiplier(st);
                    st.SideSummary = $"{rec.SideCopies} body grab points per hand (pose {body.Asset.name}, grip sound of {rec.SideItem}/{ssrc.name}): {body.Note}";
                }
                else if (ssrc != null && rec.Body) st.SideSummary = "no side grip: the pot's wall could not be measured";
                else if (ssrc != null && SideGrip(shape, sbw, ssrc, out var spos, out var srot, out shw))
                {
                    st.SideSource = ssrc; st.SidePosition = spos; st.SideRotation = srot; st.SideCopies = rec.SideCopies;
                    st.SideBase = spos; st.SideBaseSet = true;
                    st.SideRotBase = srot; st.SideRotBaseSet = true;
                    if (sideFit.TryGetValue(id, out var fit))
                    {
                        var Uf = spos - Vector3.Dot(spos, axis.normalized) * axis.normalized; Uf = Uf.sqrMagnitude > 1e-8f ? Uf.normalized : shape.Side;
                        var Tf = Vector3.Cross(axis.normalized, Uf).normalized;
                        var Ef = shape.Scale * (shape.Center + shape.RimTop * shape.Axis + shape.RimRadius * Uf);
                        var tf = Quaternion.AngleAxis(fit.ang, Tf);
                        st.SidePosition = Ef + tf * (spos + fit.off - Ef);
                        st.SideRotation = tf * srot;
                    }
                    SideMultiplier(st);
                    st.SideSummary = $"{rec.SideItem}/{ssrc.name} (pose {ssrc.mainPose.name}) x {rec.SideCopies}: {shw}; {st.SideMulNote}";
                }
                else st.SideSummary = "no side grip: " + (sbw.Error ?? (ssrc == null ? $"{rec.SideItem} has no grab point '{rec.SideGrabPoint}' with a pose (it has: {sbw.PointNames})" : shw));
            }
            st.Summary = $"{e.item}/{src.name} (pose {src.mainPose.name}), {st.Copies} grab point(s) around {PropShape.Fmt(st.Axis)}, shape {(st.Shape == "point" ? "point" : "borrowed " + ShapeName(src))}, position {PropShape.Fmt(st.Position)} m, rotation ({eul.x:0.#}, {eul.y:0.#}, {eul.z:0.#}), move {PropShape.Fmt(st.Move)}, turn {PropShape.Fmt(st.Turn)} ({how})" +
                         (st.BothFaces ? $"; the same {st.Copies} on the other face (turned over about the rim radius)" : "") + (st.SideSummary != null ? "; side: " + st.SideSummary : "");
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
            bool weight = st.BothFaces || st.SideSource != null;     // the game's own rotation weighting decides face / rim vs wall
            for (int k = 0; k < st.Copies; k++)
            {
                var around = Quaternion.AngleAxis(360f * k / st.Copies, st.Axis);
                // 4.3: a pose file for the group replaces the borrowed pose on these grab points (PoseFiles)
                PoseFiles.Use(AddGrip(g, st.Source, "F45 grip " + k, around * pos, around * rot, S, st.Shape, false, weight), PoseFiles.GripGroup(g.PropId));
            }
            if (st.BothFaces)
                for (int k = 0; k < st.Copies; k++)
                {
                    // the other face: the same grip turned over about the rim radius in the disc's mid-plane, so its
                    // position is the exact mirror through that plane and the same hand holds it the same way from behind
                    var around = Quaternion.AngleAxis(360f * k / st.Copies, st.Axis);
                    Vector3 pf = around * pos; Quaternion rf = around * rot;
                    var d = pf - st.FaceCenter; var radial = d - Vector3.Dot(d, st.FaceNormal) * st.FaceNormal;
                    if (radial.sqrMagnitude < 1e-8f) continue;
                    var flip = Quaternion.AngleAxis(180f, radial.normalized);
                    PoseFiles.Use(AddGrip(g, st.Source, "F45 grip back " + k, st.FaceCenter + flip * d, flip * rf, S, st.Shape, true, true), PoseFiles.GripGroup(g.PropId));
                }
            if (st.SideSource != null && st.Body != null)
                // 4.3: the body grips, each hand its own (PotBodyGrip); not offered to a distance grab, as before
                for (int k = 0; k < PotBodyGrip.Copies; k++)
                    for (int h = 0; h < 2; h++)
                    {
                        var around = Quaternion.AngleAxis(360f * k / PotBodyGrip.Copies, st.Axis);
                        var bg = AddGrip(g, st.SideSource, PotBodyGrip.Name(h, k), around * (st.Body.Pos[h] + st.BodyOff), around * st.Body.Rot[h], S, "point", true, true);
                        PotBodyGrip.Setup(bg, st.Body, h);
                    }
            else if (st.SideSource != null)
                for (int k = 0; k < st.SideCopies; k++)
                {
                    var around = Quaternion.AngleAxis(360f * k / st.SideCopies, st.Axis);
                    var sg = AddGrip(g, st.SideSource, "F45 grip side " + k, around * st.SidePosition, around * st.SideRotation, S, "point", true, true);
                    if (sg != null) sg.grabDistanceMul = st.SideMul;
                }
            g.GripNote = st.Summary;
            g.GripSetting = st;
        }

        static GrabPoint AddGrip(F45Grabbable g, GrabPoint src, string name, Vector3 pos, Quaternion rot, float S, string shape, bool nearOnly, bool rotationWeighting)
        {
            var go = new GameObject(name);
            go.SetActive(false);
            go.transform.SetParent(g.transform, false);
            go.transform.localPosition = pos / S;
            go.transform.localRotation = rot;
            go.transform.localScale = Vector3.one / S;          // the grab point's own scale stays 1 (poses are in meters)
            var gp = go.AddComponent<GrabPoint>();
            CopyGrabPoint(src, gp);
            if (shape == "point" && shapeField != null) { try { shapeField.SetValue(gp, Enum.ToObject(shapeField.FieldType, 0)); } catch (Exception) { } }
            if (rotationWeighting) gp.rotationWeighting = true;
            go.SetActive(true);
            g.Interactable.AddGrabPoint(gp);
            g.GripPoints.Add(gp);
            if (nearOnly) g.NearOnlyGrips.Add(gp);
            return gp;
        }

        /// <summary>3.1: a distance (laser) grab keeps the grips it had before (the disc's front face, the pots' rims): the
        /// other-face and wall grips are switched off for the duration of InteractionHand.DistanceGrab</summary>
        static readonly List<GrabPoint> suspended = new List<GrabPoint>();
        internal static void SuspendNearOnly(Component target)
        {
            var g = target != null ? target.GetComponentInParent<F45Grabbable>() : null;
            if (g == null) return;
            foreach (var gp in g.NearOnlyGrips) if (gp != null && gp.enabled) { gp.enabled = false; suspended.Add(gp); }
        }
        internal static void ResumeNearOnly()
        {
            foreach (var gp in suspended) if (gp != null) gp.enabled = true;
            suspended.Clear();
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
            g.NearOnlyGrips.Clear();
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
                    }
                    return;
                }
                PollBorrows();
                if (waiting.Count > 0)
                    foreach (var id in waiting.ToList()) { var e = EntryFor(id); if (e == null || StartBorrow(e.item).Done) ApplyId(id, "item loaded"); }
                PoseFiles.Poll();       // pose files changed on disk (4 times a second, in the mod's levels only)
                if (Time.realtimeSinceStartup < nextPoll) return;
                nextPoll = Time.realtimeSinceStartup + 1f;
                TrackHover();
                FitSideGrips();
                foreach (var g in pending.ToList()) if (g == null) pending.Remove(g); else if (g.Interactable == null || !g.Interactable.IsBeingHeld) OnDropped(g);
            }
            catch (Exception e) { Plugin.Log.LogWarning("[F45] grips: " + e.Message); }
        }

        internal string PoseNameOf(string id) => inUse.TryGetValue(id, out var st) && st.Source != null ? st.Source.mainPose.name : null;

        void OnDestroy()
        {
            // the borrowed prefabs go back to the content system with the level. 4.3: when the level's assets go
            // (src\Teardown.cs), not in the middle of the scene's teardown: the last handle of an item unloads its bundle
            // (AssetBundle.Unload(true)) at once, its materials and textures with it
            var list = new List<GripBorrow>(borrows.Values);
            borrows.Clear();
            if (Current == this) Current = null;
            F45Teardown.Dispose(null, (_, when) =>
            {
                int n = 0;
                foreach (var bw in list)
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
                    catch (Exception e) { Plugin.Log.LogWarning("[F45] grips: releasing " + bw.Item + ": " + e.Message); }
                }
                return $"grips: {n} borrowed item prefab(s) released {when}";
            });
        }
    }
}
