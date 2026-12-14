// Friendly 45 Range: H3VR's default vault props and items.
//   F45HitTarget / F45HitRelay: a bullet hit (the game's own IGetHit, called on the collider's GameObject by
//   ProjectileCbHitSend) shatters a clay pot or pigeon into H3VR's own shard pieces, or knocks a standee over.
//   VaultItems: H3VR2 stand-ins for H3VR's guns, magazines, and ammunition, spawned with Items.SpawnItemAsync (the
//   Vendo's Spawnr path) at the positions H3VR's vault file gives.
using System;
using System.Collections.Generic;
using System.Linq;
using Footlong;
using Footlong.Ballistics;
using Footlong.Content;
using UnityEngine;

namespace Friendly45Range
{
    /// <summary>The game's own hit interface (IGetHit) on every collider of a breakable prop: H3VR2's bullets
    /// (ProjectileCbHitSend) and explosions reach H3VR's damage rules through it.</summary>
    public class F45HitRelay : MonoBehaviour, IGetHit
    {
        public F45Shatter Shatter;
        public F45SodaCan Soda;
        public F45Steel Steel;
        internal static int Hits;
        internal static string Last;

        void IGetHit.OnHit(in HitSummary hit)
        {
            var d = DamageMapping.FromHit(hit);
            Hits++;
            Last = $"{name}: {d} from {hit.Hits.Length} hit(s), {hit.TotalEnergy:F0} J incident";
            Apply(d);
        }

        internal void Apply(F45Damage d)
        {
            if (Shatter != null && Shatter.isActiveAndEnabled) Shatter.Damage(d);
            if (Soda != null && Soda.isActiveAndEnabled) Soda.Damage(d);
            if (Steel != null && Steel.isActiveAndEnabled) Steel.Damage(d);
        }
    }

    /// <summary>H3VR2 hit -> H3VR Damage. H3VR's BallisticProjectile sets Dam_TotalKinetic to the kinetic energy the
    /// bullet lost in the object (joules) and splits it into blunt and piercing parts; H3VR2's hit events carry the
    /// projectile's mass and velocity before and after the object, so the same energy is computed here and split evenly.
    /// Explosions (see Explosions) arrive as class Explosive.</summary>
    internal static class DamageMapping
    {
        internal static F45Damage FromHit(in HitSummary hit)
        {
            float lost = 0f;
            var hs = hit.Hits;
            for (int i = 0; i < hs.Length; i++)
            {
                var e = hs[i];
                lost += Mathf.Max(0f, e.KineticEnergy - e.KineticEnergyAfter);
            }
            if (lost <= 0f) lost = hit.TotalEnergy;
            var v = hit.AverageVelocity;
            var dir = v.sqrMagnitude > 1e-8f ? v.normalized : -hit.AverageNormal;
            // every bullet and every grenade fragment is a projectile, as H3VR's shrapnel is (BallisticProjectile); the
            // blast itself is H3VR's radius damage, applied by Explosions.Blast when a grenade goes off
            var cls = F45DamageClass.Projectile;
            return new F45Damage
            {
                Class = cls, TotalKinetic = lost, Blunt = lost * 0.5f, Piercing = lost * 0.5f,
                Point = hit.AveragePoint, HitNormal = hit.AverageNormal, StrikeDir = dir,
            };
        }
    }

    internal static class VaultItems
    {
        // H3VR vault ObjectID -> H3VR2 item names to try (ItemDef asset names, first found wins), exact or closest, why.
        // Kept in step with notes/DESIGN.md ("Vault items").
        internal static readonly Dictionary<string, (string[] names, string match, string why)> Map = new Dictionary<string, (string[], string, string)>
        {
            ["M1911Classic"] = (new[] { "M1911A1" }, "exact", "the same pistol (Colt M1911A1, .45 ACP)"),
            ["MagazineM1911"] = (new[] { "M1911A1_7rd_Magazine" }, "exact", "the M1911A1's 7-round magazine"),
            ["MosinM38"] = (new[] { "Mosin9130" }, "closest", "H3VR2 has the Mosin-Nagant 91/30 (same 7.62x54mmR family), not the M38 carbine"),
            ["762x54mmRStripperClip"] = (new[] { "StripperClip_Mosin" }, "exact", "the Mosin's 7.62x54mmR stripper clip"),
            ["Sako85"] = (new[] { "M24A2", "M24A1" }, "closest", "no Sako 85; the M24 is H3VR2's bolt-action rifle with a detachable box magazine"),
            ["MagazineSako85"] = (new[] { "Magazine_M24A2" }, "closest", "the M24A2's box magazine"),
            ["Scope3-12x"] = (new[] { "Scope_VRZ_6_36x56mm", "Scope_VRZ_1_6x24mm" }, "closest", "a variable hunting scope; the VRZ 6-36x covers its top magnifications"),
            ["DT11"] = (new[] { "CoachGun12g" }, "closest", "no over-under; the coach gun is H3VR2's two-barrel 12-gauge break action"),
            ["BreakActionShorty"] = (new[] { "ThrowbackSingleShotgun_12Gauge", "CoachGun12g" }, "closest", "a short 12-gauge break action"),
            ["MTs255Shorty"] = (new[] { "Model37_Stakeout" }, "closest", "no revolver shotgun; the Model 37 Stakeout is H3VR2's short 12-gauge"),
            ["CyberHandgun"] = (new[] { "Modern1911", "M1911A1" }, "closest", "H3VR's fictional handgun; a modern pistol in its place"),
            ["MagazineCyberHandgun"] = (new[] { "M1911_8rd_Magazine" }, "closest", "the Modern 1911's magazine"),
            ["PinnedGrenadeM219"] = (new[] { "Grenade_M67" }, "closest", "a pin-pulled fragmentation grenade"),
            ["12GaugeShell00Buckshot"] = (new[] { "Round_12GA_2_75_00Buck" }, "exact", "12-gauge 2.75\" 00 buckshot"),
            ["12GaugeShellNo4Buckshot"] = (new[] { "Round_12GA_1_75_No4Buck" }, "exact", "12-gauge No. 4 buckshot"),
            ["12GaugeShellSlug"] = (new[] { "Round_12GA_2_75_LeadRoundSlug" }, "exact", "12-gauge slug"),
            ["12GaugeShellTripleHit"] = (new[] { "Round_12GA_2_75_00BuckMagnum" }, "closest", "a multi-projectile novelty shell; magnum buckshot"),
            ["12GaugeShellDragonsBreath"] = (new[] { "Round_12GA_3_5_00BuckMagnum" }, "closest", "incendiary novelty shell; no counterpart"),
            ["12GaugeShellFreedomfetti"] = (new[] { "Round_12GA_2_75_00BuckFrangible" }, "closest", "confetti novelty shell; frangible buckshot"),
            ["12GaugeShellSWAG12FA"] = (new[] { "Round_12GA_1_75_LeadRoundSlug" }, "closest", "a solid-projectile novelty shell; a slug"),
            ["M3Carbine"] = (new[] { "M4A1" }, "closest", "no M1/M2/M3 carbine; the M4A1 is H3VR2's carbine"),
            ["MagazineM2Carbine"] = (new[] { "Magazine_USGI_30rd" }, "closest", "the M4A1's 30-round magazine"),
            ["Mk12Mod1"] = (new[] { "M4A1" }, "closest", "the same AR-15 platform and 5.56 caliber"),
            ["MagazineStanagUSGI30rnd"] = (new[] { "Magazine_USGI_30rd" }, "exact", "the USGI 30-round STANAG magazine"),
            ["T12Scope"] = (new[] { "Scope_VRZ_1_6x24mm", "Scope_ACOGTA31" }, "closest", "H3VR's thermal scope; a low-power variable scope"),
        };
        // no counterpart in H3VR2: not spawned (logged)
        internal static readonly Dictionary<string, string> None = new Dictionary<string, string>
        {
            ["LockablePlatform"] = "H3VR's lockable item platform (a tool) has no H3VR2 counterpart",
            ["PVS31"] = "night-vision goggles have no H3VR2 counterpart",
        };

        internal static readonly List<string> Report = new List<string>();
        internal static readonly List<GameObject> Spawned = new List<GameObject>();

        internal static void Spawn(LevelBuilder b, SceneData data)
        {
            Report.Clear();
            Spawned.Clear();
            LoadedList.Clear();
            Flattened = 0;
            if (data.items == null) return;
            var byName = new Dictionary<string, ItemDef>(StringComparer.OrdinalIgnoreCase);
            var all = ContentLoadManager.GetAssetsOfType<ItemDef>().Where(d => d != null).ToList();
            foreach (var d in all)
            {
                if (!byName.ContainsKey(d.name)) byName[d.name] = d;
                // also by the last part of its reference (extref://footlong.base/Item/<name>)
                string rid = null;
                try { rid = d.RefId.RefId; } catch (Exception) { }
                if (!string.IsNullOrEmpty(rid))
                {
                    var tail = rid.Substring(rid.LastIndexOf('/') + 1);
                    if (!byName.ContainsKey(tail)) byName[tail] = d;
                }
            }
            var tables = b.TableBounds(data);
            foreach (var it in data.items)
            {
                if ((it.mask & b.Mask) == 0) continue;
                if (None.TryGetValue(it.id, out var why0)) { Report.Add($"{it.id}: not spawned ({why0})"); continue; }
                b.Stats.ItemsWanted++;
                ItemDef def = null; string used = null;
                if (Map.TryGetValue(it.id, out var m))
                    foreach (var n in m.names) if (byName.TryGetValue(n, out def)) { used = n; break; }
                if (def == null)
                {
                    string near = "";
                    if (Map.ContainsKey(it.id))
                    {
                        var key = Map[it.id].names[0];
                        key = key.Length > 5 ? key.Substring(0, 5) : key;
                        near = string.Join(", ", all.Select(d => d.name).Where(n => n.IndexOf(key, StringComparison.OrdinalIgnoreCase) >= 0).Take(8));
                    }
                    Report.Add($"{it.id}: no H3VR2 item found ({(Map.ContainsKey(it.id) ? string.Join("/", Map[it.id].names) : "not in the map")}); item defs with a similar name: [{near}]");
                    continue;
                }
                b.Stats.ItemsResolved++;
                var pos = Env.V3(it.pos) + Vector3.up * 0.03f;
                Bounds onTable = default; bool table = false;
                // keep what H3VR had on a table on its top (H3VR2's items are larger; some sat near the edge)
                foreach (var tb in tables)
                {
                    var p0 = Env.V3(it.pos);
                    if (p0.x < tb.min.x - 0.25f || p0.x > tb.max.x + 0.25f || p0.z < tb.min.z - 0.25f || p0.z > tb.max.z + 0.25f) continue;
                    if (Mathf.Abs(p0.y - tb.max.y) > 0.25f) continue;
                    const float edge = 0.1f;
                    pos = new Vector3(Mathf.Clamp(p0.x, tb.min.x + edge, tb.max.x - edge), tb.max.y + 0.06f, Mathf.Clamp(p0.z, tb.min.z + edge, tb.max.z - edge));
                    onTable = tb; table = true;
                    break;
                }
                var fwd = Env.V3(it.forward); var up = Env.V3(it.up);
                var rot = fwd.sqrMagnitude > 1e-6f ? Quaternion.LookRotation(fwd, up.sqrMagnitude > 1e-6f ? up : Vector3.up) : Quaternion.identity;
                Report.Add($"{it.id} -> {used} ({m.match}) at {pos}");
                SpawnOne(b, def, pos, rot, table, onTable, fwd, it, all);
            }
            foreach (var r in Report) Plugin.Log.LogInfo("[Friendly45] vault item: " + r);
        }

        /// <summary>H3VR2's model differs from H3VR's: lie it on its largest face (thinnest axis up), its long axis along
        /// H3VR's yaw, resting on the table top and inside its edges.</summary>
        static void LayFlat(GameObject go, Bounds tb, Vector3 h3Fwd)
        {
            var t = go.transform;
            var keep = t.rotation;
            t.rotation = Quaternion.identity;
            var rs = go.GetComponentsInChildren<Renderer>(false);
            if (rs.Length == 0) { t.rotation = keep; return; }
            var lb = rs[0].bounds;
            foreach (var r in rs) lb.Encapsulate(r.bounds);
            var size = lb.size;
            Vector3[] ax = { Vector3.right, Vector3.up, Vector3.forward };
            int thin = 0, lng = 0;
            for (int i = 1; i < 3; i++) { if (size[i] < size[thin]) thin = i; if (size[i] > size[lng]) lng = i; }
            var r1 = Quaternion.FromToRotation(ax[thin], Vector3.up);
            var longDir = r1 * ax[lng]; longDir.y = 0;
            var yaw = h3Fwd; yaw.y = 0;
            if (yaw.sqrMagnitude < 1e-4f) yaw = Vector3.forward;
            var r2 = longDir.sqrMagnitude > 1e-4f ? Quaternion.FromToRotation(longDir.normalized, yaw.normalized) : Quaternion.identity;
            t.rotation = r2 * r1;
            Physics.SyncTransforms();
            var wb = rs[0].bounds;
            foreach (var r in rs) wb.Encapsulate(r.bounds);
            var shift = new Vector3(0, tb.max.y + 0.01f - wb.min.y, 0);
            const float edge = 0.04f;
            if (wb.min.x + shift.x < tb.min.x + edge) shift.x = tb.min.x + edge - wb.min.x;
            if (wb.max.x + shift.x > tb.max.x - edge) shift.x = tb.max.x - edge - wb.max.x;
            if (wb.min.z < tb.min.z + edge) shift.z = tb.min.z + edge - wb.min.z;
            if (wb.max.z + shift.z > tb.max.z - edge) shift.z = tb.max.z - edge - wb.max.z;
            t.position += shift;
            var rb = go.GetComponent<Rigidbody>();
            if (rb != null) { rb.position = t.position; rb.rotation = t.rotation; rb.linearVelocity = Vector3.zero; rb.angularVelocity = Vector3.zero; }
            Flattened++;
        }

        internal static int Flattened;

        static async void SpawnOne(LevelBuilder b, ItemDef def, Vector3 pos, Quaternion rot, bool table, Bounds tb, Vector3 h3Fwd, ItemInfo it, List<ItemDef> all)
        {
            try
            {
                var go = await Items.SpawnItemAsync(def, pos, rot);
                if (go != null && b != null) { b.Stats.ItemsSpawned++; Spawned.Add(go); }
                if (go != null && table) LayFlat(go, tb, h3Fwd);
                if (go != null && it.rounds != null && it.rounds.Length > 0) Load(go, def, it, all);
            }
            catch (Exception e) { Plugin.Log.LogWarning($"[Friendly45] spawning {def.name} failed: {e.Message}"); }
        }

        // ---- loaded magazines and clips (H3VR's VaultElement.LoadedRoundsInMag, FireArmRoundClass values)
        internal class Loaded { public string Id, Container, Round, Note; public GameObject Go; public int Stored, Expected, Capacity; }
        internal static readonly List<Loaded> LoadedList = new List<Loaded>();

        // H3VR FireArmRoundClass -> name fragments of H3VR2 rounds, in order of preference (closest kind of bullet)
        static readonly Dictionary<int, (string[] keys, string why)> ClassKeys = new Dictionary<int, (string[], string)>
        {
            [0] = (new[] { "_FMJ_", "Ball" }, "ball"),
            [1] = (new[] { "_FMJ_", "Ball" }, "full metal jacket"),
            [2] = (new[] { "_JHP" }, "hollow point"),
            [4] = (new[] { "Tracer" }, "tracer"),
            [5] = (new[] { "_AP_" }, "armor piercing"),
            [33] = (new[] { "PlusP", "_JHP" }, "H3VR's sci-fi 'Slugger' (a heavy-hitting round): the hottest load in the caliber"),
        };

        static string H3Class(int c) => c == 0 ? "Ball" : c == 1 ? "FMJ" : c == 2 ? "JHP" : c == 4 ? "Tracer" : c == 5 ? "AP" : c == 33 ? "DSM_Slugger" : "class " + c;

        static void Load(GameObject go, ItemDef def, ItemInfo it, List<ItemDef> all)
        {
            var rec = new Loaded { Id = it.id, Container = def.name, Go = go, Stored = it.rounds.Length };
            LoadedList.Add(rec);
            try
            {
                if (!def.TryGetProperty<ItemRoundContainerDef>(out var rc) || rc == null) { rec.Note = "no round-container property"; return; }
                rec.Capacity = Mathf.RoundToInt(rc.Capacity);
                var compatible = new HashSet<RoundTypeDef>(rc.CompatibleRoundTypes ?? new RoundTypeDef[0]);
                ItemDef dflt = rc.DefaultRound;
                // the H3VR class most rounds in it have (H3VR's vault magazines hold one kind)
                int cls = it.rounds.GroupBy(x => x).OrderByDescending(g => g.Count()).First().Key;
                var cands = new List<ItemDef>();
                foreach (var d in all)
                    if (d.TryGetProperty<ItemRoundDef>(out var rd) && rd != null && rd.ParentType != null && (compatible.Count == 0 || compatible.Contains(rd.ParentType)))
                        cands.Add(d);
                ItemDef pick = null; string why = "";
                if (ClassKeys.TryGetValue(cls, out var ck))
                    foreach (var key in ck.keys)
                    {
                        var hits = cands.Where(d => d.name.IndexOf(key, StringComparison.OrdinalIgnoreCase) >= 0).OrderBy(d => d.name, StringComparer.Ordinal).ToList();
                        if (hits.Count == 0) continue;
                        pick = dflt != null && hits.Contains(dflt) ? dflt : hits[0];
                        why = ck.why;
                        break;
                    }
                if (pick == null) { pick = dflt; why = "no closer match: the container's own default round"; }
                if (pick == null) { rec.Note = "no round found"; return; }
                rec.Round = pick.name;
                rec.Expected = rec.Capacity > 0 ? Mathf.Min(rec.Stored, rec.Capacity) : rec.Stored;
                bool ok = RoundContainerUtil.TryLoadRoundContainer(go, pick, rec.Stored);
                rec.Note = $"H3VR {H3Class(cls)} x{rec.Stored} -> {pick.name} ({why}), capacity {rec.Capacity}{(ok ? "" : ", NOT LOADED")}";
                Plugin.Log.LogInfo($"[Friendly45] loaded {it.id} ({def.name}): {rec.Note}");
            }
            catch (Exception e) { rec.Note = "loading failed: " + e.Message; Plugin.Log.LogWarning($"[Friendly45] loading {def.name}: {e}"); }
        }

        /// <summary>the rounds now in a spawned magazine or clip (-1: none of the game's containers on it)</summary>
        internal static int RoundCount(GameObject go)
        {
            if (go == null) return -1;
            if (go.TryGetComponent<Magazine>(out var m)) return m.RoundCount();
            if (go.TryGetComponent<StripperClip>(out var s)) return s.RoundCount();
            return -1;
        }
    }
}
