// Where the cache lives and how it is replaced, without Unity or BepInEx types, so the same code is tested outside the
// game (tools/tests/SetupTest.cs).
//
//   <cache>            the cache the plugin reads (BepInEx\cache\F45Redux unless General.CachePath says otherwise)
//   <cache>.lock       held open, unshared, by the game instance (or the extractor run by hand) that is writing a cache
//   <cache>.new-<pid>  an extraction in progress; renamed to <cache> only when the extractor finished and verified it
//   <cache>.old        the cache being replaced, for the moment of the swap
//
// A cache is good only when its manifest.json (written last by the extractor) says complete, has this plugin's format
// and a new enough extractor, and every file it lists is there with its size. A folder that is still being written is
// never named <cache>, so a crash or a second instance cannot make a half-written cache look good.
using System;
using System.Collections.Generic;
using System.IO;

namespace F45Redux
{
    internal static class CacheStore
    {
        internal const string LockSuffix = ".lock", NewSuffix = ".new-", OldSuffix = ".old";

        /// <summary>null when the cache in dir is complete and readable by this plugin; otherwise why not, as a short
        /// sentence. manifest is set when manifest.json could be read.</summary>
        internal static string Check(string dir, int format, string minExtractor, out Manifest manifest)
        {
            manifest = null;
            try
            {
                if (!Directory.Exists(dir))
                    return "there is no converted copy of the levels yet";
                string mp = Path.Combine(dir, "manifest.json");
                if (!File.Exists(mp))
                    return "the converted copy of the levels is incomplete";
                manifest = Newtonsoft.Json.JsonConvert.DeserializeObject<Manifest>(File.ReadAllText(mp));
                if (manifest == null || !manifest.complete || manifest.files == null)
                    return "the converted copy of the levels is incomplete";
                if (manifest.format != format || !AtLeast(manifest.extractor, minExtractor))
                    return "the converted copy of the levels was made by an older version of the mod";
                foreach (var kv in manifest.files)
                {
                    // 4.3: files the plugin itself writes into the cache while the game runs (the Vendo's icons) are not
                    // converted data: present, missing, or half written, they never make the cache look damaged. An
                    // extractor run by hand into a folder that already held them listed them in the manifest.
                    if (IsRunTimeFile(kv.Key)) continue;
                    var p = Path.Combine(dir, kv.Key);
                    if (!File.Exists(p) || new FileInfo(p).Length != kv.Value.size)
                        return "the converted copy of the levels is damaged (" + kv.Key + " is missing or the wrong size)";
                }
                return null;
            }
            catch (Exception e)
            {
                return "the converted copy of the levels could not be read (" + e.GetType().Name + ": " + e.Message + ")";
            }
        }

        /// <summary>4.3: a file the plugin writes into the cache folder at run time, not the extractor: the Vendo's icons
        /// (vendo_*.png at the top: vendo_thing_flinger_3x1_lit.png, 4.2's vendo_thing_flinger.png, vendo_light_*.png) and
        /// anything in a runtime\ subfolder. The cache check and the extractor's manifest leave them out
        /// (tools\f45x\verify.py, is_runtime_file, says the same).</summary>
        internal static bool IsRunTimeFile(string rel)
        {
            if (string.IsNullOrEmpty(rel)) return false;
            var r = rel.Replace('\\', '/');
            if (r.StartsWith("runtime/", StringComparison.OrdinalIgnoreCase)) return true;
            return r.IndexOf('/') < 0 && r.StartsWith("vendo_", StringComparison.OrdinalIgnoreCase) && r.EndsWith(".png", StringComparison.OrdinalIgnoreCase);
        }

        static bool AtLeast(string have, string need)
        {
            try { return new Version(string.IsNullOrEmpty(have) ? "0.0.0" : have) >= new Version(need); }
            catch (Exception) { return false; }
        }

        /// <summary>the lock for writing the cache, or null when another program holds it. Dispose it to release; the
        /// system releases it too when the process ends, so a crash leaves no stale lock.</summary>
        internal static FileStream TryLock(string cacheDir)
        {
            try
            {
                var parent = Path.GetDirectoryName(Path.GetFullPath(cacheDir));
                if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
                return new FileStream(cacheDir + LockSuffix, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }

        internal static string TempDir(string cacheDir, int pid) => cacheDir + NewSuffix + pid;

        static bool IsEmpty(string dir) => Directory.GetFileSystemEntries(dir).Length == 0;

        /// <summary>a folder this plugin may replace whole: missing, empty, or a cache (or a failed one) it made</summary>
        internal static bool IsOurs(string dir)
        {
            if (!Directory.Exists(dir) || IsEmpty(dir)) return true;
            foreach (var n in new[] { "manifest.json", "extract_log.txt", "scene.json" })
                if (File.Exists(Path.Combine(dir, n))) return true;
            return false;
        }

        /// <summary>with the lock held: what earlier runs left (unfinished extractions, a swap cut short) is deleted.
        /// Returns the folders that could not be deleted (in use).</summary>
        internal static List<string> CleanLeftovers(string cacheDir)
        {
            var left = new List<string>();
            var full = Path.GetFullPath(cacheDir);
            var parent = Path.GetDirectoryName(full);
            if (string.IsNullOrEmpty(parent) || !Directory.Exists(parent)) return left;
            var name = Path.GetFileName(full);
            foreach (var d in Directory.GetDirectories(parent, name + ".*"))
            {
                var n = Path.GetFileName(d);
                if (!n.StartsWith(name + NewSuffix, StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(n, name + OldSuffix, StringComparison.OrdinalIgnoreCase))
                    continue;
                try { Directory.Delete(d, true); }
                catch (Exception) { left.Add(d); }
            }
            return left;
        }

        /// <summary>with the lock held: the finished extraction in tmp becomes the cache. The old cache, if any, is
        /// moved aside first and deleted after.</summary>
        internal static void Commit(string tmp, string cacheDir)
        {
            if (!IsOurs(cacheDir))
                throw new IOException(cacheDir + " holds other files, so it is not replaced. Set General.CachePath to an empty folder or clear it.");
            string old = cacheDir + OldSuffix;
            if (Directory.Exists(old)) Directory.Delete(old, true);
            if (Directory.Exists(cacheDir)) Directory.Move(cacheDir, old);
            try { Directory.Move(tmp, cacheDir); }
            catch (Exception)
            {
                if (Directory.Exists(old) && !Directory.Exists(cacheDir)) Directory.Move(old, cacheDir);
                throw;
            }
            try { if (Directory.Exists(old)) Directory.Delete(old, true); } catch (Exception) { }
        }

        /// <summary>with the lock held, when there is no cache at cacheDir: a cache found in one of the old places (the
        /// "cache" folder next to the DLL, before 4.0) is moved to cacheDir. Returns the folder it came from, or null.</summary>
        internal static string Migrate(string cacheDir, IEnumerable<string> oldDirs, Action<string> log)
        {
            if (Directory.Exists(cacheDir) && File.Exists(Path.Combine(cacheDir, "manifest.json"))) return null;
            foreach (var old in oldDirs)
            {
                if (string.IsNullOrEmpty(old)) continue;
                try
                {
                    if (!File.Exists(Path.Combine(old, "manifest.json"))) continue;
                    if (string.Equals(Path.GetFullPath(old).TrimEnd('\\', '/'), Path.GetFullPath(cacheDir).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
                        continue;
                    var parent = Path.GetDirectoryName(Path.GetFullPath(cacheDir));
                    if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
                    if (Directory.Exists(cacheDir))
                    {
                        if (!IsEmpty(cacheDir)) return null;       // something else is there: left alone, extracted anew
                        Directory.Delete(cacheDir, false);
                    }
                    Directory.Move(old, cacheDir);
                    return old;
                }
                catch (Exception e)
                {
                    log?.Invoke("The converted levels in " + old + " could not be moved to " + cacheDir + " (" + e.Message + "). They are made again instead.");
                }
            }
            return null;
        }

        internal enum Renamed { Nothing, Moved, Failed }

        /// <summary>4.2, with the lock of cacheDir held: the cache of the mod's old name (oldDir) becomes cacheDir, once,
        /// with its kept log (oldDir.extract_log.txt). Its lock file is deleted. Only when cacheDir holds nothing yet:
        /// otherwise the old folder is left as it is. why says what went wrong when it Failed.</summary>
        internal static Renamed MoveRenamed(string oldDir, string cacheDir, out string why)
        {
            why = null;
            try
            {
                if (string.IsNullOrEmpty(oldDir) || !Directory.Exists(oldDir) || IsEmpty(oldDir) || !IsOurs(oldDir))
                    return Renamed.Nothing;
                if (string.Equals(Path.GetFullPath(oldDir).TrimEnd('\\', '/'), Path.GetFullPath(cacheDir).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
                    return Renamed.Nothing;
                if (Directory.Exists(cacheDir) && !IsEmpty(cacheDir))
                    return Renamed.Nothing;
                using (var held = TryLock(oldDir))
                {
                    if (held == null)
                    {
                        why = "another program is writing it";
                        return Renamed.Failed;
                    }
                    CleanLeftovers(oldDir);
                    if (Directory.Exists(cacheDir)) Directory.Delete(cacheDir, false);
                    Directory.Move(oldDir, cacheDir);
                }
                string log = oldDir + ".extract_log.txt", newLog = cacheDir + ".extract_log.txt";
                try { if (File.Exists(log) && !File.Exists(newLog)) File.Move(log, newLog); } catch (Exception) { }
                try { File.Delete(oldDir + LockSuffix); } catch (Exception) { }
                return Renamed.Moved;
            }
            catch (Exception e)
            {
                why = e.Message;
                return Renamed.Failed;
            }
        }
    }
}
