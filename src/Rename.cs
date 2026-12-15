// 4.2: the mod is F45-Redux. Up to 4.1 it was "Friendly 45 Range". What players already have under the old name is
// carried over once, with one log line each and never an error. No Unity or BepInEx types here, so the same code is
// tested outside the game (tools/tests/SetupTest.cs).
//   - The config file retubed.mods.friendly45range.cfg becomes retubed.mods.f45redux.cfg (Plugin.Awake, before any
//     Bind, then Config.Reload: BepInEx made and read the plugin's ConfigFile in the constructor, before Awake).
//   - The section [Friendly 45 Settings] becomes [F45-Redux Settings] (Plugin.MoveOldSection, through BepInEx's
//     orphaned entries).
//   - The cache BepInEx\cache\Friendly45Range, with its .lock and .extract_log.txt, becomes BepInEx\cache\F45Redux
//     (FirstRun.Start, CacheStore.MoveRenamed). A rename on the same drive, so nothing is converted again.
//   - An old copy still installed (Friendly45Range.dll anywhere below BepInEx\plugins) has the old GUID, so BepInEx
//     loads it next to this one and both would register the levels. This plugin then stays off, says so in one line, and
//     leaves the old copy's config and cache as they are, so the old copy keeps working until it is removed.
// What keeps the old name on purpose: the scene guids (made from the old GUID; the vault matches scene saves by them),
// the content module friendly45.retubed with its RefIds and def names, and the shader names inside the bundle.
using System;
using System.Collections.Generic;
using System.IO;

namespace F45Redux
{
    internal static class OldName
    {
        /// <summary>the plugin GUID of 1.0 to 4.1 (and the name of its config file)</summary>
        internal const string Guid = "retubed.mods.friendly45range";
        internal const string Dll = "Friendly45Range.dll";
        /// <summary>the cache folder's name in BepInEx\cache, and the plugin folder of a copy installed by hand</summary>
        internal const string Folder = "Friendly45Range";
        internal const string Section = "Friendly 45 Settings";
        /// <summary>the old mod's name, as the Mods page shows it</summary>
        internal const string Title = "Friendly 45 Range";

        /// <summary>every old DLL below the plugins folder, sorted. BepInEx loads every DLL there, in any subfolder; the
        /// Mods page moves a mod that is off out of it (BepInEx\disabled), so what is found here is loaded.</summary>
        internal static List<string> Copies(string pluginsDir)
        {
            var found = new List<string>();
            Walk(pluginsDir, 0, found);
            found.Sort(StringComparer.OrdinalIgnoreCase);
            return found;
        }

        static void Walk(string dir, int depth, List<string> found)
        {
            if (string.IsNullOrEmpty(dir) || depth > 8) return;
            try
            {
                if (!Directory.Exists(dir)) return;
                foreach (var f in Directory.GetFiles(dir, Dll))
                    if (string.Equals(Path.GetFileName(f), Dll, StringComparison.OrdinalIgnoreCase)) found.Add(f);
                foreach (var d in Directory.GetDirectories(dir))
                    Walk(d, depth + 1, found);
            }
            catch (Exception) { }
        }

        /// <summary>the old config file, next to newPath, becomes newPath when newPath is not there yet. Returns the old
        /// file's path when it was carried over, null when there was nothing to do. Throws when it could not be.</summary>
        internal static string MoveConfig(string newPath)
        {
            if (string.IsNullOrEmpty(newPath) || File.Exists(newPath)) return null;
            string old = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(newPath)) ?? ".", Guid + ".cfg");
            if (!File.Exists(old) || string.Equals(Path.GetFullPath(old), Path.GetFullPath(newPath), StringComparison.OrdinalIgnoreCase))
                return null;
            try { File.Move(old, newPath); }
            catch (Exception)
            {
                if (File.Exists(newPath)) throw;
                File.Copy(old, newPath, false);         // the old file stays when it cannot be moved
            }
            return old;
        }
    }
}
