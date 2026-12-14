// Friendly 45 Range: the borrowed Indoor Range's projectile bounds. H3VR2 freezes and deletes every bullet that leaves
// the box of the scene's GlobalProjectileDelete (BallisticFreezeSystem: !bounds.Contains(position) -> frozen, deleted
// after FreezeDeleteTime). The Indoor Range's box is center (-3.25, 0, -39.3), extents (38.3, 30.1, 83.8): x -41.5..35,
// y -30..30, z -123..44.5 (read from its scene bundle). Friendly 45's range reaches z 166 (the far gong) and its scenery
// 2.5 km, so bullets vanished past z 44.5 without an impact (2.7 headset report: "an invisible barrier around the gong";
// a shot from close by still hit because a bullet resolves its first step before the freeze check). The level sets the
// box to its own extent, as the game's procedural levels do (GridLevelGenerator: GlobalProjectileDelete.SetBounds),
// and puts the scene's box back when it is left.
using System;
using System.Reflection;
using Footlong.Ballistics.Content;
using UnityEngine;

namespace Friendly45Range
{
    public partial class LevelBuilder
    {
        internal GlobalProjectileDelete ProjectileDelete;
        internal Bounds ProjectileBounds, ProjectileBoundsBefore;
        internal bool ProjectileBoundsSet;
        static readonly FieldInfo FreezeField = typeof(GlobalProjectileDelete).GetField("_freezeSetings", BindingFlags.Instance | BindingFlags.NonPublic);

        internal static bool ReadProjectileBounds(GlobalProjectileDelete d, out Bounds b)
        {
            b = default;
            if (d == null || FreezeField == null) return false;
            var s = (Footlong.Ballistics.ProjectileFreezeSettings)FreezeField.GetValue(d);
            b = s.Bounds;
            return true;
        }

        void ExtendProjectileBounds(SceneData data)
        {
            ProjectileDelete = FindAnyObjectByType<GlobalProjectileDelete>();
            if (ProjectileDelete == null) { Plugin.Log.LogWarning("[Friendly45] no GlobalProjectileDelete in the scene: bullets keep the game's standard 5 km box"); return; }
            ReadProjectileBounds(ProjectileDelete, out ProjectileBoundsBefore);
            // the level's own extent: every static renderer of this variant (terrain and scenery, 2.5 km out), plus a
            // margin; high enough for shots into the sky to fall back in
            bool any = false; var b = new Bounds();
            foreach (var r in data.renderers)
            {
                if ((r.mask & Mask) == 0 || r.mesh < 0 || r.space == "body") continue;
                var mb = data.meshes[r.mesh].bounds;
                var rb = new Bounds(); rb.SetMinMax(new Vector3(mb[0], mb[1], mb[2]), new Vector3(mb[3], mb[4], mb[5]));
                if (!any) { b = rb; any = true; } else b.Encapsulate(rb);
            }
            if (!any) return;
            var min = b.min - new Vector3(50f, 50f, 50f);
            var max = b.max + new Vector3(50f, 500f, 50f);
            b.SetMinMax(min, max);
            b.Encapsulate(ProjectileBoundsBefore);
            ProjectileDelete.SetBounds(b);
            ProjectileBounds = b;
            ProjectileBoundsSet = true;
            Plugin.Log.LogInfo($"[Friendly45] bullets live within {b.min}..{b.max} (the Indoor Range's box was {ProjectileBoundsBefore.min}..{ProjectileBoundsBefore.max})");
        }

        void RestoreProjectileBounds()
        {
            if (!ProjectileBoundsSet) return;
            ProjectileBoundsSet = false;
            try { if (ProjectileDelete != null) ProjectileDelete.SetBounds(ProjectileBoundsBefore); } catch (Exception) { }
        }
    }
}
