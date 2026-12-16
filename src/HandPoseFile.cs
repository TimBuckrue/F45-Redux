// HandPoseFile.cs: reads and writes H3VR2 hand pose files (JSON, "format": 1) and turns them into the game's
// HandPoseAsset. One file, no dependencies beyond the game and Unity: copy it into your plugin's source folder.
// You may change the namespace. MIT license.
//
// The format, in short (the full description is in the documentation that came with this file):
//   {
//     "format": 1,
//     "name": "MyPose",
//     "notes": "optional text",
//     "madeFor": { "item": "optional", "grabPoint": "optional" },
//     "right": {
//       "hold":  { "position": [x, y, z], "rotation": [x, y, z, w] },
//       "bones": { "IndexProximal": { "rotation": [x, y, z, w], "position": [x, y, z] }, ... }
//     },
//     "left": { ... }
//   }
// Everything is in the game's own convention (Unity: left-handed, Y up, meters). "hold" is the wrist bone's position
// and rotation in the grab point's frame. Each bone's rotation is its local rotation (relative to its parent bone), as
// HandPose.boneRotations holds it. "position" is optional: a bone without one keeps the game's relaxed hand's. A bone
// that is not listed keeps the relaxed hand's rotation too. A file with one hand only gets the other hand mirrored
// across the object's mirror plane through the grab point: by default the grab point's local y-z plane, the game's own
// rule (position x negated, rotation y and z negated); the plugin that reads the file may name another local plane
// (mirrorAxis 1: x-z, 2: x-y), where the object is symmetric about that one instead. MirrorAxisOf finds the plane from
// the two hands of one of the game's own pose assets.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Footlong;
using UnityEngine;

namespace HandPoseFiles
{
    /// <summary>one pose file: both hands (always set after reading), and where the pose was made</summary>
    public sealed class HandPoseData
    {
        public string Name = "", Notes = "", Item = "", GrabPoint = "";
        public HandPose Right, Left;
        /// <summary>which hands the file itself had (the other one is mirrored)</summary>
        public bool HadRight, HadLeft;
    }

    public static class HandPoseFile
    {
        public const int Format = 1;

        /// <summary>the 26 bones, in the game's order (HandPose.BoneIndex)</summary>
        public static readonly string[] BoneNames =
        {
            "Palm", "Wrist", "ThumbMetacarpal", "ThumbProximal", "ThumbDistal", "ThumbTip",
            "IndexMetacarpal", "IndexProximal", "IndexIntermediate", "IndexDistal", "IndexTip",
            "MiddleMetacarpal", "MiddleProximal", "MiddleIntermediate", "MiddleDistal", "MiddleTip",
            "RingMetacarpal", "RingProximal", "RingIntermediate", "RingDistal", "RingTip",
            "LittleMetacarpal", "LittleProximal", "LittleIntermediate", "LittleDistal", "LittleTip",
        };

        /// <summary>each bone's parent bone (-1: the wrist, whose frame is the grab point's)</summary>
        public static readonly int[] Parents = { 1, -1, 1, 2, 3, 4, 1, 6, 7, 8, 9, 1, 11, 12, 13, 14, 1, 16, 17, 18, 19, 1, 21, 22, 23, 24 };

        public static int BoneIndex(string name)
        {
            for (int i = 0; i < BoneNames.Length; i++) if (string.Equals(BoneNames[i], name, StringComparison.OrdinalIgnoreCase)) return i;
            return -1;
        }

        // ------------------------------------------------------------------------------------------ reading
        /// <summary>a pose file as a new HandPoseAsset (both hands); false with a one-line reason when the file is bad</summary>
        public static bool TryLoad(string path, out HandPoseAsset asset, out string error, int mirrorAxis = 0)
        {
            asset = null;
            if (!TryRead(path, out var d, out error, mirrorAxis)) return false;
            asset = ToAsset(d, d.Name);
            return true;
        }

        /// <summary>mirrorAxis: the local axis of the grab point that is the normal of the object's mirror plane (0 x, the
        /// game's rule; 1 y; 2 z), for a file with one hand</summary>
        public static bool TryRead(string path, out HandPoseData data, out string error, int mirrorAxis = 0)
        {
            data = null;
            string text;
            try { text = File.ReadAllText(path, Encoding.UTF8); }
            catch (Exception e) { error = "cannot read the file: " + e.GetType().Name; return false; }
            if (!TryParse(text, out data, out error, mirrorAxis)) return false;
            if (string.IsNullOrEmpty(data.Name)) data.Name = Path.GetFileNameWithoutExtension(path);
            return true;
        }

        public static bool TryParse(string json, out HandPoseData data, out string error, int mirrorAxis = 0)
        {
            data = null; error = null;
            object root;
            try { root = new MiniJson(json).Parse(); }
            catch (Exception e) { error = "not valid JSON: " + e.Message; return false; }
            if (!(root is Dictionary<string, object> o)) { error = "the file is not a JSON object"; return false; }
            if (!o.TryGetValue("format", out var f) || !(f is double fd) || (int)fd != Format) { error = "\"format\" must be " + Format; return false; }
            var d = new HandPoseData { Name = Str(o, "name"), Notes = Str(o, "notes") };
            if (o.TryGetValue("madeFor", out var mf) && mf is Dictionary<string, object> mfo) { d.Item = Str(mfo, "item"); d.GrabPoint = Str(mfo, "grabPoint"); }
            if (o.TryGetValue("right", out var r) && r != null)
            {
                if (!ReadHand(r, Footlong.Input.XRHand.Right, out d.Right, out error)) { error = "right hand: " + error; return false; }
                d.HadRight = true;
            }
            if (o.TryGetValue("left", out var l) && l != null)
            {
                if (!ReadHand(l, Footlong.Input.XRHand.Left, out d.Left, out error)) { error = "left hand: " + error; return false; }
                d.HadLeft = true;
            }
            if (d.Right == null && d.Left == null) { error = "the file has neither \"right\" nor \"left\""; return false; }
            if (d.Right == null) d.Right = Mirror(d.Left, mirrorAxis);
            if (d.Left == null) d.Left = Mirror(d.Right, mirrorAxis);
            data = d;
            return true;
        }

        static string Str(Dictionary<string, object> o, string k) => o.TryGetValue(k, out var v) && v is string s ? s : "";

        static bool ReadHand(object node, Footlong.Input.XRHand hand, out HandPose pose, out string error)
        {
            pose = HandPose.Default(hand);
            error = null;
            if (!(node is Dictionary<string, object> h)) { error = "must be an object"; return false; }
            if (!h.TryGetValue("hold", out var hold) || !(hold is Dictionary<string, object> ho)) { error = "\"hold\" is missing"; return false; }
            if (!Vec(ho, "position", 2f, out var hp, out error) || !Quat(ho, "rotation", out var hq, out error)) { error = "hold: " + error; return false; }
            pose.bonePositions[1] = hp; pose.boneRotations[1] = hq;
            if (h.TryGetValue("bones", out var bones) && bones != null)
            {
                if (!(bones is Dictionary<string, object> bo)) { error = "\"bones\" must be an object"; return false; }
                foreach (var kv in bo)
                {
                    int i = BoneIndex(kv.Key);
                    if (i < 0) { error = "unknown bone \"" + kv.Key + "\""; return false; }
                    if (i == 1) { error = "the wrist is set by \"hold\", not in \"bones\""; return false; }
                    if (!(kv.Value is Dictionary<string, object> b)) { error = kv.Key + " must be an object"; return false; }
                    if (!Quat(b, "rotation", out var q, out error)) { error = kv.Key + ": " + error; return false; }
                    pose.boneRotations[i] = q;
                    if (b.ContainsKey("position"))
                    {
                        if (!Vec(b, "position", 0.5f, out var p, out error)) { error = kv.Key + ": " + error; return false; }
                        pose.bonePositions[i] = p;
                    }
                }
            }
            return true;
        }

        static bool Nums(Dictionary<string, object> o, string k, int n, out double[] v, out string error)
        {
            v = null; error = null;
            if (!o.TryGetValue(k, out var x) || !(x is List<object> a) || a.Count != n) { error = $"\"{k}\" must be {n} numbers"; return false; }
            v = new double[n];
            for (int i = 0; i < n; i++)
            {
                if (!(a[i] is double d) || double.IsNaN(d) || double.IsInfinity(d)) { error = $"\"{k}\" must be {n} numbers"; return false; }
                v[i] = d;
            }
            return true;
        }

        static bool Vec(Dictionary<string, object> o, string k, float limit, out Vector3 v, out string error)
        {
            v = Vector3.zero;
            if (!Nums(o, k, 3, out var a, out error)) return false;
            if (System.Math.Abs(a[0]) > limit || System.Math.Abs(a[1]) > limit || System.Math.Abs(a[2]) > limit) { error = $"\"{k}\" is more than {limit} m away"; return false; }
            v = new Vector3((float)a[0], (float)a[1], (float)a[2]);
            return true;
        }

        static bool Quat(Dictionary<string, object> o, string k, out Quaternion q, out string error)
        {
            q = Quaternion.identity;
            if (!Nums(o, k, 4, out var a, out error)) return false;
            double len = System.Math.Sqrt(a[0] * a[0] + a[1] * a[1] + a[2] * a[2] + a[3] * a[3]);
            if (len < 0.5 || len > 1.5) { error = $"\"{k}\" is not a rotation (quaternion length {len:0.###})"; return false; }
            q = new Quaternion((float)(a[0] / len), (float)(a[1] / len), (float)(a[2] / len), (float)(a[3] / len));
            return true;
        }

        // ------------------------------------------------------------------------------------------ to and from the game
        public static HandPoseAsset ToAsset(HandPoseData d, string assetName)
        {
            var a = ScriptableObject.CreateInstance<HandPoseAsset>();
            a.name = string.IsNullOrEmpty(assetName) ? "HandPoseFile" : assetName;
            a.hideFlags = HideFlags.DontUnloadUnusedAsset;
            CopyInto(d, a);
            return a;
        }

        /// <summary>the file's poses copied into an existing asset, in place: a hand that holds a grab point using it
        /// shows the change on the next frame (the game copies the asset's pose every frame)</summary>
        public static void CopyInto(HandPoseData d, HandPoseAsset target)
        {
            if (target.rightHandPose == null) target.rightHandPose = new HandPose(Footlong.Input.XRHand.Right);
            if (target.leftHandPose == null) target.leftHandPose = new HandPose(Footlong.Input.XRHand.Left);
            CopyPose(d.Right, target.rightHandPose);
            CopyPose(d.Left, target.leftHandPose);
            target.rightHandPose.hand = Footlong.Input.XRHand.Right;
            target.leftHandPose.hand = Footlong.Input.XRHand.Left;
        }

        public static void CopyPose(HandPose src, HandPose dst)
        {
            if (dst.bonePositions == null || dst.bonePositions.Length != 26) dst.bonePositions = new Vector3[26];
            if (dst.boneRotations == null || dst.boneRotations.Length != 26) dst.boneRotations = new Quaternion[26];
            for (int i = 0; i < 26; i++) { dst.bonePositions[i] = src.bonePositions[i]; dst.boneRotations[i] = src.boneRotations[i]; }
        }

        public static HandPose Clone(HandPose src)
        {
            var p = new HandPose(src.hand);
            CopyPose(src, p);
            return p;
        }

        public static HandPoseData FromAsset(HandPoseAsset a, string name)
        {
            var d = new HandPoseData { Name = name ?? (a != null ? a.name : "") };
            d.Right = a != null && HandPose.Valid(a.rightHandPose) ? Clone(a.rightHandPose) : HandPose.Default(Footlong.Input.XRHand.Right);
            d.Left = a != null && HandPose.Valid(a.leftHandPose) ? Clone(a.leftHandPose) : HandPose.Default(Footlong.Input.XRHand.Left);
            d.Right.hand = Footlong.Input.XRHand.Right; d.Left.hand = Footlong.Input.XRHand.Left;
            d.HadRight = d.HadLeft = true;
            return d;
        }

        /// <summary>the other hand's pose, mirrored across the grab point's local plane whose normal is axis (0 x, 1 y, 2 z).
        /// Every bone by the game's own rule (HandAnimator's mirrored copy: position x negated, rotation y and z negated).
        /// The wrist in the grab point's frame: with axis 0 the same rule; otherwise its position has that axis negated and
        /// its rotation is M * R * Mx, which is a half turn (about z for axis 1, about y for axis 2) times the rule's.</summary>
        public static HandPose Mirror(HandPose src, int axis = 0)
        {
            var p = new HandPose(src.hand == Footlong.Input.XRHand.Left ? Footlong.Input.XRHand.Right : Footlong.Input.XRHand.Left);
            for (int i = 0; i < 26; i++)
            {
                var v = src.bonePositions[i]; var q = src.boneRotations[i];
                p.bonePositions[i] = new Vector3(-v.x, v.y, v.z);
                p.boneRotations[i] = new Quaternion(q.x, -q.y, -q.z, q.w);
            }
            if (axis == 1 || axis == 2)
            {
                var v = src.bonePositions[1];
                p.bonePositions[1] = axis == 1 ? new Vector3(v.x, -v.y, v.z) : new Vector3(v.x, v.y, -v.z);
                var turn = axis == 1 ? new Quaternion(0f, 0f, 1f, 0f) : new Quaternion(0f, 1f, 0f, 0f);
                p.boneRotations[1] = turn * p.boneRotations[1];
            }
            return p;
        }

        /// <summary>the local axis of the grab point's mirror plane that a pose asset's own two hands use (its left hold is
        /// its right hold mirrored across that plane, within 3 mm and 3 degrees), or 0 (the game's rule) when none fits</summary>
        public static int MirrorAxisOf(HandPoseAsset a)
        {
            if (a == null || !HandPose.Valid(a.rightHandPose) || !HandPose.Valid(a.leftHandPose)) return 0;
            int best = 0; float bestCost = float.MaxValue;
            for (int axis = 0; axis < 3; axis++)
            {
                var m = Mirror(a.rightHandPose, axis);
                float dp = (m.bonePositions[1] - a.leftHandPose.bonePositions[1]).magnitude;
                var q1 = m.boneRotations[1]; var q2 = a.leftHandPose.boneRotations[1];
                double dot = System.Math.Abs((double)q1.x * q2.x + (double)q1.y * q2.y + (double)q1.z * q2.z + (double)q1.w * q2.w);
                double ang = 2 * System.Math.Acos(System.Math.Min(1.0, dot)) * 180 / System.Math.PI;
                if (dp < 0.003f && ang < 3 && dp * 1000f + ang < bestCost) { bestCost = dp * 1000f + (float)ang; best = axis; }
            }
            return best;
        }

        // ------------------------------------------------------------------------------------------ writing
        /// <summary>the pose as a format 1 file; bone positions are written only where they differ from the relaxed hand's</summary>
        public static string ToJson(HandPoseData d)
        {
            var sb = new StringBuilder();
            sb.Append("{\n  \"format\": ").Append(Format).Append(",\n");
            sb.Append("  \"name\": ").Append(Q(d.Name)).Append(",\n");
            if (!string.IsNullOrEmpty(d.Notes)) sb.Append("  \"notes\": ").Append(Q(d.Notes)).Append(",\n");
            if (!string.IsNullOrEmpty(d.Item) || !string.IsNullOrEmpty(d.GrabPoint))
                sb.Append("  \"madeFor\": { \"item\": ").Append(Q(d.Item)).Append(", \"grabPoint\": ").Append(Q(d.GrabPoint)).Append(" },\n");
            WriteHand(sb, "right", d.Right, Footlong.Input.XRHand.Right);
            sb.Append(",\n");
            WriteHand(sb, "left", d.Left, Footlong.Input.XRHand.Left);
            sb.Append("\n}\n");
            return sb.ToString();
        }

        static void WriteHand(StringBuilder sb, string key, HandPose p, Footlong.Input.XRHand hand)
        {
            var rest = HandPose.Default(hand);
            sb.Append("  \"").Append(key).Append("\": {\n");
            sb.Append("    \"hold\": { \"position\": ").Append(V(p.bonePositions[1])).Append(", \"rotation\": ").Append(Qt(p.boneRotations[1])).Append(" },\n");
            sb.Append("    \"bones\": {");
            bool first = true;
            for (int i = 0; i < 26; i++)
            {
                if (i == 1) continue;
                sb.Append(first ? "\n" : ",\n"); first = false;
                sb.Append("      \"").Append(BoneNames[i]).Append("\": { \"rotation\": ").Append(Qt(p.boneRotations[i]));
                if ((p.bonePositions[i] - rest.bonePositions[i]).sqrMagnitude > 1e-12f) sb.Append(", \"position\": ").Append(V(p.bonePositions[i]));
                sb.Append(" }");
            }
            sb.Append("\n    }\n  }");
        }

        static string F(float x) => x.ToString("G9", CultureInfo.InvariantCulture);
        static string V(Vector3 v) => "[" + F(v.x) + ", " + F(v.y) + ", " + F(v.z) + "]";
        static string Qt(Quaternion q) => "[" + F(q.x) + ", " + F(q.y) + ", " + F(q.z) + ", " + F(q.w) + "]";

        public static string Q(string s)
        {
            var sb = new StringBuilder("\"");
            foreach (var c in s ?? "")
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4")); else sb.Append(c);
                        break;
                }
            }
            return sb.Append('"').ToString();
        }

        // ------------------------------------------------------------------------------------------ a small JSON reader
        /// <summary>objects become Dictionary&lt;string, object&gt;, arrays List&lt;object&gt;, numbers double</summary>
        public sealed class MiniJson
        {
            readonly string s; int i;
            public MiniJson(string text) { s = text ?? ""; }

            public object Parse()
            {
                var v = Value(0);
                Ws();
                if (i < s.Length) throw new FormatException("extra text at character " + i);
                return v;
            }

            void Ws() { while (i < s.Length && char.IsWhiteSpace(s[i])) i++; }

            object Value(int depth)
            {
                if (depth > 64) throw new FormatException("nested too deep");
                Ws();
                if (i >= s.Length) throw new FormatException("unexpected end");
                char c = s[i];
                if (c == '{')
                {
                    i++; var o = new Dictionary<string, object>(StringComparer.Ordinal);
                    Ws(); if (i < s.Length && s[i] == '}') { i++; return o; }
                    while (true)
                    {
                        Ws(); var k = Str();
                        Ws(); Expect(':');
                        o[k] = Value(depth + 1);
                        Ws();
                        if (i < s.Length && s[i] == ',') { i++; continue; }
                        Expect('}'); return o;
                    }
                }
                if (c == '[')
                {
                    i++; var a = new List<object>();
                    Ws(); if (i < s.Length && s[i] == ']') { i++; return a; }
                    while (true)
                    {
                        a.Add(Value(depth + 1));
                        Ws();
                        if (i < s.Length && s[i] == ',') { i++; continue; }
                        Expect(']'); return a;
                    }
                }
                if (c == '"') return Str();
                if (Word("true")) return true;
                if (Word("false")) return false;
                if (Word("null")) return null;
                int st = i;
                while (i < s.Length && "+-0123456789.eE".IndexOf(s[i]) >= 0) i++;
                if (st == i || !double.TryParse(s.Substring(st, i - st), NumberStyles.Float, CultureInfo.InvariantCulture, out var d))
                    throw new FormatException("unexpected character at " + st);
                return d;
            }

            bool Word(string w)
            {
                if (string.CompareOrdinal(s, i, w, 0, w.Length) != 0) return false;
                i += w.Length; return true;
            }

            void Expect(char c)
            {
                if (i >= s.Length || s[i] != c) throw new FormatException($"'{c}' expected at character {i}");
                i++;
            }

            string Str()
            {
                Expect('"');
                var sb = new StringBuilder();
                while (true)
                {
                    if (i >= s.Length) throw new FormatException("unterminated string");
                    char c = s[i++];
                    if (c == '"') return sb.ToString();
                    if (c != '\\') { sb.Append(c); continue; }
                    if (i >= s.Length) throw new FormatException("unterminated string");
                    char e = s[i++];
                    switch (e)
                    {
                        case '"': sb.Append('"'); break;
                        case '\\': sb.Append('\\'); break;
                        case '/': sb.Append('/'); break;
                        case 'b': sb.Append('\b'); break;
                        case 'f': sb.Append('\f'); break;
                        case 'n': sb.Append('\n'); break;
                        case 'r': sb.Append('\r'); break;
                        case 't': sb.Append('\t'); break;
                        case 'u':
                            if (i + 4 > s.Length) throw new FormatException("bad \\u escape");
                            sb.Append((char)int.Parse(s.Substring(i, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture)); i += 4; break;
                        default: throw new FormatException("bad escape");
                    }
                }
            }
        }
    }

    /// <summary>a folder of pose files watched by their write times: call Changed() a few times a second; it returns the
    /// names (file name without .json) that appeared, changed, or were removed since the last call</summary>
    public sealed class HandPoseFolder
    {
        public readonly string Folder;
        readonly Dictionary<string, DateTime> seen = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        bool first = true;

        public HandPoseFolder(string folder) { Folder = folder; }

        public string PathOf(string name) => Path.Combine(Folder, name + ".json");

        public List<string> Changed()
        {
            var outp = new List<string>();
            var now = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (Directory.Exists(Folder))
                    foreach (var f in Directory.GetFiles(Folder, "*.json"))
                        now[Path.GetFileNameWithoutExtension(f)] = File.GetLastWriteTimeUtc(f);
            }
            catch (Exception) { return outp; }
            foreach (var kv in now)
                if (first || !seen.TryGetValue(kv.Key, out var t) || t != kv.Value) outp.Add(kv.Key);
            foreach (var k in seen.Keys) if (!now.ContainsKey(k)) outp.Add(k);
            seen.Clear();
            foreach (var kv in now) seen[kv.Key] = kv.Value;
            first = false;
            return outp;
        }
    }
}
