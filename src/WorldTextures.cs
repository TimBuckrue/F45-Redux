// 4.1: the level's world textures follow RETUBED's own Texture Quality (Recomp Graphics, 0.2.13 and later), the way
// the game's world textures do. RETUBED moves the offset of one texture mipmap limit group, "RecompWorld"
// (port: RecompGraphics.cs; the group is in the player's QualitySettings, recomp\player\game_settings.py), and never
// the global limit. A texture a plugin makes ignores mipmap limits unless it is made with a MipmapLimitDescriptor that
// names a group, so the level's world textures are made in that group.
//
// Which textures are world textures: RETUBED's own rule (recomp\player\mipgroups.py, is_world): a texture some material
// uses, with more than one mip level, whose largest side is over 256 px, whose name does not say reticle, noise, or
// lut, and that no sprite uses. Here: every texture of the cache that a material of the level uses, less the clay
// thrower panel's sprite atlases and the particle textures (no material of the level uses those: they are set on the
// panel's images and the particle renderers), less the small ones and the data names. Everything else keeps its full
// size at every setting, as RETUBED's UI and data textures do.
//
// Unity re-uploads a script-made texture when the limit changes only while it keeps a readable CPU copy (about 515 MB
// more memory for this level). The level's textures are not readable, as before, so a change of the group's offset in
// the level is followed by making the world textures again from the cache (LevelBuilder.Update, as 3.0's own Texture
// Quality row did); each is uploaded at the new limit.
//
// Without the group (RETUBED 0.2.12 and older), or when Unity refuses it, the textures are made as before, at full
// resolution, with one log line.
using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using UnityEngine;

namespace F45Redux
{
    internal static class F45Textures
    {
        internal const string Group = "RecompWorld";
        internal const int Small = 256;
        static readonly Regex DataName = new Regex("reticle|noise|lut", RegexOptions.IgnoreCase);

        static bool checkedGroup, available;
        internal static string State = "not checked";

        /// <summary>whether RETUBED's Texture Quality group exists here; checked once (at start), with one log line</summary>
        internal static bool Available
        {
            get
            {
                if (!checkedGroup) Check();
                return available;
            }
        }

        internal static void Check()
        {
            checkedGroup = true;
            try
            {
                available = TextureMipmapLimitGroups.HasGroup(Group);
                if (available)
                {
                    var s = QualitySettings.GetTextureMipmapLimitSettings(Group);
                    State = $"group {Group} (offset {s.limitBias}, {s.limitBiasMode})";
                    Plugin.Log.LogInfo($"[F45] textures: the level's world textures follow RETUBED's Texture Quality ({State}).");
                }
                else
                {
                    State = "no group " + Group;
                    Plugin.Log.LogInfo($"[F45] textures: this RETUBED has no Texture Quality group ({Group}). The level's textures stay at full resolution.");
                }
            }
            catch (Exception e)
            {
                available = false;
                State = "unavailable (" + e.GetType().Name + ")";
                Plugin.Log.LogInfo($"[F45] textures: RETUBED's Texture Quality group could not be read ({e.Message}). The level's textures stay at full resolution.");
            }
        }

        /// <summary>Unity refused a texture in the group: the rest are made as before, with one log line</summary>
        internal static void Refused(Exception e)
        {
            if (!available) return;
            available = false;
            State = "refused by Unity (" + e.GetType().Name + ")";
            Plugin.Log.LogInfo($"[F45] textures: Unity refused the group {Group} ({e.Message}). The level's textures stay at full resolution.");
        }

        /// <summary>the group's offset now, or int.MinValue without the group</summary>
        internal static int Offset()
        {
            if (!Available) return int.MinValue;
            try { return QualitySettings.GetTextureMipmapLimitSettings(Group).limitBias; }
            catch (Exception) { return int.MinValue; }
        }

        /// <summary>which of the cache's textures are world textures (by id), by the rule above</summary>
        internal static bool[] WorldSet(SceneData d)
        {
            int n = d.textures?.Count ?? 0;
            var used = new bool[n];
            void Use(int i) { if (i >= 0 && i < n) used[i] = true; }
            if (d.materials != null)
                foreach (var m in d.materials)
                {
                    Use(m.@base); Use(m.normal); Use(m.pbr); Use(m.emissionMap); Use(m.detail);
                }
            var keep = new HashSet<int>();
            if (d.breakables?.flinger?.sprites != null)
                foreach (var s in d.breakables.flinger.sprites) keep.Add(s.texture);
            if (d.breakables?.fx != null)
                foreach (var fx in d.breakables.fx)
                    if (fx?.systems != null)
                        foreach (var sys in fx.systems)
                            if (sys?.renderer != null) keep.Add(sys.renderer.texture);
            var world = new bool[n];
            foreach (var t in d.textures)
            {
                if (t == null || t.id < 0 || t.id >= n) continue;
                world[t.id] = used[t.id] && !keep.Contains(t.id) && t.mips > 1 && Math.Max(t.width, t.height) > Small &&
                              !DataName.IsMatch(t.name ?? "");
            }
            return world;
        }
    }
}
