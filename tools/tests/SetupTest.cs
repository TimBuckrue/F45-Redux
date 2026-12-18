// Offline test of the plugin's cache handling and progress relay (no Unity, no game): src/CacheStore.cs,
// src/ProgressRelay.cs, src/CacheModel.cs, src/Rename.cs (4.2: the old name carried over), and src/TileText.cs (4.3.1:
// the Hub tile's wording and counted progress), compiled with the
// game's Newtonsoft.Json and run on RETUBED's .NET by test_setup.py.  dotnet SetupTest.dll <scratch folder>
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using F45Redux;

static class SetupTest
{
    static int pass, fail;

    static void Check(string what, bool ok, string detail = "")
    {
        if (ok) pass++; else fail++;
        Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {what}{(detail.Length > 0 ? ": " + detail : "")}");
    }

    const int Format = 7;
    const string Min = "2.9.0";

    static void MakeCache(string dir, int format = Format, string extractor = "2.9.0", bool complete = true, bool writeManifest = true)
    {
        Directory.CreateDirectory(Path.Combine(dir, "tex"));
        File.WriteAllText(Path.Combine(dir, "scene.json"), "{}");
        File.WriteAllBytes(Path.Combine(dir, "tex", "a.f45t"), new byte[123]);
        File.WriteAllText(Path.Combine(dir, "extract_log.txt"), "log");
        if (!writeManifest) return;
        File.WriteAllText(Path.Combine(dir, "manifest.json"),
            "{\"format\": " + format + ", \"extractor\": \"" + extractor + "\", \"complete\": " + (complete ? "true" : "false") +
            ", \"total_bytes\": 125, \"files\": {\"scene.json\": {\"size\": 2, \"sha256\": \"x\"}, \"tex/a.f45t\": {\"size\": 123, \"sha256\": \"y\"}}}");
    }

    static string Fresh(string root, string name)
    {
        var d = Path.Combine(root, name);
        if (Directory.Exists(d)) Directory.Delete(d, true);
        Directory.CreateDirectory(d);
        return d;
    }

    static int Main(string[] args)
    {
        string root = Path.GetFullPath(args.Length > 0 ? args[0] : "scratch");
        Directory.CreateDirectory(root);

        // ---- cache states
        var b = Fresh(root, "states");
        string c = Path.Combine(b, "F45Redux");
        Check("missing cache", CacheStore.Check(c, Format, Min, out _) == "there is no converted copy of the levels yet");
        MakeCache(c, writeManifest: false);
        Check("partial cache (no manifest: the extractor writes it last)", CacheStore.Check(c, Format, Min, out _)?.Contains("incomplete") == true);
        MakeCache(c, complete: false);
        Check("partial cache (manifest not complete)", CacheStore.Check(c, Format, Min, out _)?.Contains("incomplete") == true);
        MakeCache(c, format: 6);
        Check("old cache format", CacheStore.Check(c, Format, Min, out _)?.Contains("older version") == true);
        MakeCache(c, extractor: "2.8.0");
        Check("old extractor", CacheStore.Check(c, Format, Min, out _)?.Contains("older version") == true);
        MakeCache(c);
        Check("good cache", CacheStore.Check(c, Format, Min, out var man) == null && man != null && man.total_bytes == 125);
        // 4.3: the plugin's own run-time files (the Vendo's icons) never make a cache look damaged: added, removed, or
        // half written, and also when an extractor run in place listed them in the manifest (4.3.0's first runs: the
        // manifest listed 4.2's vendo_thing_flinger.png, the plugin deleted it, every later start converted again)
        {
            var icons = new[] { "vendo_thing_flinger.png", "vendo_thing_flinger_3x1.png", "vendo_light_KlashLight.png", "vendo_light_CompactFlashlight1.png", "runtime/x.bin" };
            File.WriteAllText(Path.Combine(c, "manifest.json"),
                "{\"format\": " + Format + ", \"extractor\": \"2.9.0\", \"complete\": true, \"total_bytes\": 125, \"files\": {\"scene.json\": {\"size\": 2, \"sha256\": \"x\"}, \"tex/a.f45t\": {\"size\": 123, \"sha256\": \"y\"}" +
                string.Concat(icons.Select(n => ", \"" + n + "\": {\"size\": 479318, \"sha256\": \"z\"}")) + "}}");
            Directory.CreateDirectory(Path.Combine(c, "runtime"));
            var states = new List<string>();
            foreach (var mode in new[] { "absent", "present", "truncated", "empty" })
            {
                foreach (var n in icons)
                {
                    var p = Path.Combine(c, n);
                    if (mode == "absent") { if (File.Exists(p)) File.Delete(p); }
                    else File.WriteAllBytes(p, new byte[mode == "present" ? 479318 : mode == "truncated" ? 1000 : 0]);
                }
                var why = CacheStore.Check(c, Format, Min, out _);
                if (why != null) states.Add(mode + ": " + why);
            }
            foreach (var n in icons) { var p = Path.Combine(c, n); if (File.Exists(p)) File.Delete(p); }
            Check("run-time icons listed in the manifest, absent, present, truncated, or empty: the cache stays good", states.Count == 0, string.Join(" | ", states));
            MakeCache(c);
            foreach (var n in icons) File.WriteAllBytes(Path.Combine(c, n), new byte[17]);
            Check("run-time icons not in the manifest, half written: the cache stays good", CacheStore.Check(c, Format, Min, out _) == null);
            foreach (var n in icons) File.Delete(Path.Combine(c, n));
            Check("run-time files are only the icons at the top and runtime\\",
                  CacheStore.IsRunTimeFile("vendo_light_ScoutFlashlight.png") && CacheStore.IsRunTimeFile("runtime\\a.bin") && !CacheStore.IsRunTimeFile("thumb_day.png") &&
                  !CacheStore.IsRunTimeFile("tex/vendo_a.png") && !CacheStore.IsRunTimeFile("scene.json") && !CacheStore.IsRunTimeFile("vendo_thing_flinger.json"));
            MakeCache(c);
        }
        File.WriteAllBytes(Path.Combine(c, "tex", "a.f45t"), new byte[5]);
        Check("damaged cache (a file the wrong size)", CacheStore.Check(c, Format, Min, out _)?.Contains("damaged") == true);
        File.Delete(Path.Combine(c, "tex", "a.f45t"));
        Check("damaged cache (a file missing)", CacheStore.Check(c, Format, Min, out _)?.Contains("tex/a.f45t") == true);
        File.WriteAllText(Path.Combine(c, "manifest.json"), "{ not json");
        Check("unreadable manifest", CacheStore.Check(c, Format, Min, out _)?.Contains("could not be read") == true);

        // ---- the lock
        b = Fresh(root, "lock");
        c = Path.Combine(b, "sub", "F45Redux");
        var l1 = CacheStore.TryLock(c);
        var l2 = CacheStore.TryLock(c);
        Check("lock: the first taker gets it (its folder is made)", l1 != null && File.Exists(c + ".lock"));
        Check("lock: a second taker (another game) does not", l2 == null);
        l1?.Dispose();
        var l3 = CacheStore.TryLock(c);
        Check("lock: free again once released", l3 != null);
        l3?.Dispose();

        // ---- leftovers, commit, foreign folders
        b = Fresh(root, "commit");
        c = Path.Combine(b, "F45Redux");
        MakeCache(c, format: 6);
        MakeCache(c + ".new-111");
        Directory.CreateDirectory(c + ".old");
        Directory.CreateDirectory(Path.Combine(b, "F45ReduxOther"));
        Directory.CreateDirectory(c + ".newish");
        var left = CacheStore.CleanLeftovers(c);
        Check("leftovers: unfinished conversions and a cut-short swap deleted", !Directory.Exists(c + ".new-111") && !Directory.Exists(c + ".old") && left.Count == 0);
        Check("leftovers: other folders and the cache itself kept", Directory.Exists(Path.Combine(b, "F45ReduxOther")) && Directory.Exists(c + ".newish") && Directory.Exists(c));
        string tmp = CacheStore.TempDir(c, 222);
        MakeCache(tmp);
        Check("before commit: the old cache is not good", CacheStore.Check(c, Format, Min, out _) != null);
        CacheStore.Commit(tmp, c);
        Check("commit: the new cache is in place and good", CacheStore.Check(c, Format, Min, out _) == null && !Directory.Exists(tmp) && !Directory.Exists(c + ".old"));
        var foreign = Path.Combine(b, "Games");
        Directory.CreateDirectory(foreign);
        File.WriteAllText(Path.Combine(foreign, "save.dat"), "mine");
        Check("a folder with other files is not ours", !CacheStore.IsOurs(foreign) && CacheStore.IsOurs(c) && CacheStore.IsOurs(Path.Combine(b, "nothing")));
        tmp = CacheStore.TempDir(foreign, 333);
        MakeCache(tmp);
        bool refused = false;
        try { CacheStore.Commit(tmp, foreign); } catch (IOException) { refused = true; }
        Check("commit refuses to replace a folder with other files", refused && File.Exists(Path.Combine(foreign, "save.dat")));

        // ---- moving a 3.x cache from the plugin's folder
        b = Fresh(root, "migrate");
        string plugin = Path.Combine(b, "plugins", OldName.Folder);
        string old = Path.Combine(plugin, "cache");
        MakeCache(old);
        c = Path.Combine(b, "cache", "F45Redux");
        var logs = new List<string>();
        var from = CacheStore.Migrate(c, new[] { Path.Combine(b, "nowhere"), old }, logs.Add);
        Check("migrate: the old cache is moved, not converted again", from == old && !Directory.Exists(old) && CacheStore.Check(c, Format, Min, out _) == null, string.Join(" | ", logs));
        MakeCache(old);
        Check("migrate: nothing moved when the new place has a cache", CacheStore.Migrate(c, new[] { old }, logs.Add) == null && Directory.Exists(old));
        var target = Path.Combine(b, "occupied");
        Directory.CreateDirectory(target);
        File.WriteAllText(Path.Combine(target, "other.txt"), "x");
        Check("migrate: nothing moved onto a folder with other files", CacheStore.Migrate(target, new[] { old }, logs.Add) == null && Directory.Exists(old) && File.Exists(Path.Combine(target, "other.txt")));

        // ---- 4.2: the mod's old name (Friendly 45 Range) carried over
        b = Fresh(root, "renamed");
        string oldC = Path.Combine(b, "cache", OldName.Folder), newC = Path.Combine(b, "cache", "F45Redux");
        MakeCache(oldC);
        File.WriteAllText(oldC + ".extract_log.txt", "old log");
        File.WriteAllText(oldC + ".lock", "");
        MakeCache(oldC + ".new-444");
        var heldNew = CacheStore.TryLock(newC);
        var rn = CacheStore.MoveRenamed(oldC, newC, out var whyRn);
        heldNew?.Dispose();
        Check("renamed: the old cache moves to the new name, good, and is not converted again",
              rn == CacheStore.Renamed.Moved && !Directory.Exists(oldC) && CacheStore.Check(newC, Format, Min, out _) == null, $"{rn} {whyRn}");
        Check("renamed: the kept log moves with it, the old lock file and an unfinished conversion are gone",
              File.Exists(newC + ".extract_log.txt") && !File.Exists(oldC + ".extract_log.txt") && !File.Exists(oldC + ".lock") && !Directory.Exists(oldC + ".new-444"));
        Check("renamed: nothing to do the second time", CacheStore.MoveRenamed(oldC, newC, out _) == CacheStore.Renamed.Nothing);
        MakeCache(oldC);
        Check("renamed: a cache already under the new name is kept, the old one left as it is",
              CacheStore.MoveRenamed(oldC, newC, out _) == CacheStore.Renamed.Nothing && Directory.Exists(oldC) && CacheStore.Check(newC, Format, Min, out _) == null);
        var oldLock = CacheStore.TryLock(oldC);
        Directory.Delete(newC, true);
        var rl = CacheStore.MoveRenamed(oldC, newC, out var whyLocked);
        oldLock?.Dispose();
        Check("renamed: an old cache another program is writing is not moved", rl == CacheStore.Renamed.Failed && Directory.Exists(oldC) && !Directory.Exists(newC), whyLocked ?? "");
        Directory.CreateDirectory(newC);
        Check("renamed: an empty new folder is replaced", CacheStore.MoveRenamed(oldC, newC, out _) == CacheStore.Renamed.Moved && CacheStore.Check(newC, Format, Min, out _) == null);
        var foreignOld = Path.Combine(b, "foreign");
        Directory.CreateDirectory(foreignOld);
        File.WriteAllText(Path.Combine(foreignOld, "save.dat"), "mine");
        Check("renamed: a folder with other files is never moved", CacheStore.MoveRenamed(foreignOld, Path.Combine(b, "elsewhere"), out _) == CacheStore.Renamed.Nothing && File.Exists(Path.Combine(foreignOld, "save.dat")));

        var cfgDir = Path.Combine(b, "config");
        Directory.CreateDirectory(cfgDir);
        string oldCfg = Path.Combine(cfgDir, OldName.Guid + ".cfg"), newCfg = Path.Combine(cfgDir, "retubed.mods.f45redux.cfg");
        File.WriteAllText(oldCfg, "[" + OldName.Section + "]\nShadowQuality = Ultra\n");
        Check("config: the old file becomes the new one", OldName.MoveConfig(newCfg) == oldCfg && !File.Exists(oldCfg) && File.ReadAllText(newCfg).Contains("Ultra"));
        File.WriteAllText(oldCfg, "[" + OldName.Section + "]\nShadowQuality = Medium\n");
        Check("config: an existing new file is kept, the old file left alone", OldName.MoveConfig(newCfg) == null && File.ReadAllText(newCfg).Contains("Ultra") && File.Exists(oldCfg));
        File.Delete(oldCfg);
        File.Delete(newCfg);
        Check("config: nothing to carry over", OldName.MoveConfig(newCfg) == null && !File.Exists(newCfg));

        var plugins = Path.Combine(b, "plugins");
        Directory.CreateDirectory(Path.Combine(plugins, "H3VR2-F45_Redux"));
        File.WriteAllText(Path.Combine(plugins, "H3VR2-F45_Redux", "F45Redux.dll"), "new");
        Check("old copies: none next to the new one", OldName.Copies(plugins).Count == 0);
        Directory.CreateDirectory(Path.Combine(plugins, "H3VR2-Friendly_45_Range"));
        File.WriteAllText(Path.Combine(plugins, "H3VR2-Friendly_45_Range", OldName.Dll), "old");
        Directory.CreateDirectory(Path.Combine(plugins, "Mine", "Deep"));
        File.WriteAllText(Path.Combine(plugins, "Mine", "Deep", "friendly45range.DLL"), "old, by hand");
        File.WriteAllText(Path.Combine(plugins, "Mine", "Friendly45Range.dll.bak"), "not loaded");
        var copies = OldName.Copies(plugins);
        Check("old copies: every Friendly45Range.dll below plugins, in any folder and case, nothing else",
              copies.Count == 2 && copies.Any(x => x.Contains("H3VR2-Friendly_45_Range")) && copies.Any(x => x.Contains("Deep")), string.Join(" | ", copies));
        Check("old copies: no plugins folder", OldName.Copies(Path.Combine(b, "nowhere")).Count == 0);

        // ---- progress relay: a 100-second conversion's lines, as the extractor prints them
        var r = new ProgressRelay(2.0);
        var outs = new List<(double t, ProgressRelay.Out o)>();
        void Feed(double t, string line) { foreach (var o in r.Line(line, t)) outs.Add((t, o)); }
        void Ticks(double t0, double t1) { for (double t = t0; t < t1; t += 0.25) foreach (var o in r.Tick(t)) outs.Add((t, o)); }
        Feed(0, "13:22:59 F45-Redux extractor 2.9.0 (cache format 7); Python 3.12.10");
        Feed(0, "@@F45 say Looking for H3VR.");
        Feed(0.1, "@@F45 say H3VR is in C:\\Steam\\steamapps\\common\\H3VR");
        Feed(0.2, "@@F45 stage 0 2 2 checking H3VR's files");
        Ticks(0.2, 2);
        Feed(2, "@@F45 warn H3VR is not the build this mod was made for");
        Feed(2.1, "@@F45 stage 2 3 1 reading H3VR's scenes");
        Feed(2.5, "@@F45 stage 3 37 28 the day level");
        for (int i = 0; i < 60; i++) Feed(2.5 + i * 0.4, "13:23:10   baked something " + i);
        Ticks(2.5, 31);
        Feed(31, "@@F45 stage 37 59 18 the night level");
        Ticks(31, 95);
        Feed(95, "@@F45 done 95");
        Ticks(95, 100);
        var progress = outs.Where(x => x.o.Text.StartsWith("Converting the levels")).ToList();
        Check("relay: say lines pass at once", outs.Count(x => x.o.Text == "Looking for H3VR." && x.t == 0) == 1);
        Check("relay: warnings pass as warnings", outs.Count(x => x.o.Level == ProgressRelay.Level.Warning) == 1);
        Check("relay: detail lines are not relayed", outs.All(x => !x.o.Text.Contains("baked")) && r.Tail.Count == 15 && r.Tail.Last().Contains("baked something 59"));
        double minGap = progress.Zip(progress.Skip(1), (x, y) => y.t - x.t).DefaultIfEmpty(99).Min();
        Check("relay: progress lines at least 2 s apart", minGap >= 2.0 - 1e-9, $"{progress.Count} lines, smallest gap {minGap:0.00} s");
        double maxGap = progress.Zip(progress.Skip(1), (x, y) => y.t - x.t).DefaultIfEmpty(0).Max();
        Check("relay: a line every 2 s while the percent moves, never more than 10 s of silence, not hundreds",
              progress.Count >= 25 && progress.Count <= 50 && maxGap <= 10.0 + 1e-9, $"{progress.Count} lines, largest gap {maxGap:0.00} s");
        Check("relay: every stage is shown", new[] { "checking H3VR's files", "the day level", "the night level" }.All(s => progress.Any(p => p.o.Text.Contains(": " + s + ","))));
        var pcts = progress.Select(p => int.Parse(p.o.Text.Split(',')[1].Trim().Split('%')[0])).ToList();
        Check("relay: the percent never goes back, and stays under 100", pcts.Zip(pcts.Skip(1), (x, y) => y >= x).All(x => x) && pcts.Max() < 100, string.Join(",", pcts));
        Check("relay: nothing after done", progress.All(p => p.t < 95) && r.DoneSeconds == 95);
        Console.WriteLine("  sample: " + progress[progress.Count / 2].o.Text);
        var r2 = new ProgressRelay(2.0);
        r2.Line("@@F45 fail H3VR was not found. Steam was not found.", 1);
        r2.Line("Traceback (most recent call last):", 1);
        Check("relay: a failure's reason is kept for the one error line", r2.Failure == "H3VR was not found. Steam was not found." && r2.Tail.Count == 1);
        Check("relay: clock text", ProgressRelay.Clock(5) == "5 s" && ProgressRelay.Clock(125) == "2 min 05 s");

        // ---- 4.3.1: counted progress for the Hub's tile, and its wording
        var r3 = new ProgressRelay(2.0);
        var seen = new List<string>();
        var fracs = new List<float>();
        void Tile() { seen.Add(TileText.Step(r3.Step, r3.Steps, r3.StepName, r3.CountDone, r3.CountTotal)); fracs.Add(TileText.Done(r3.Step, r3.Steps, r3.CountDone, r3.CountTotal)); }
        Tile();
        r3.Line("@@F45 stage 0 2 2 checking H3VR's files", 0); r3.Line("@@F45 step 1 10 checking H3VR's files", 0); Tile();
        r3.Line("@@F45 step 3 10 the day level", 1); Tile();
        r3.Line("@@F45 count 5 10", 2); Tile();                                      // a count outside its step's own lines: kept (the extractor only sends it for the step)
        r3.Line("@@F45 step 9 10 textures", 3); Tile();
        r3.Line("@@F45 count 40 300", 4); Tile();
        r3.Line("@@F45 count 20 300", 5); Tile();                                    // never back
        r3.Line("@@F45 count 300 300", 6); Tile();
        r3.Line("@@F45 step 2 10 reading H3VR's scenes", 7); Tile();                 // never back
        r3.Line("@@F45 step 10 10 checking the result", 8); Tile();
        r3.Line("@@F45 count x 3", 9); r3.Line("@@F45 count 5 3", 9); r3.Line("@@F45 step 11 10 more", 9); Tile();
        Check("tile: the two levels by their names, the other steps by the extractor's", TileText.Step(4, 10, "the night level", 0, 0) == "Step 4 of 10, Spooky 45" &&
              TileText.Step(9, 10, "textures", 1, 2) == "Step 9 of 10, textures 50%", TileText.Step(4, 10, "the night level", 0, 0));
        Check("tile: before the first step it says what it does", seen[0] == "Looking for H3VR" && fracs[0] == 0f, seen[0]);
        Check("tile: steps counted, the step's items in percent, never back",
              string.Join("|", seen.Skip(1)) == "Step 1 of 10, checking H3VR's files|Step 3 of 10, Friendly 45|Step 3 of 10, Friendly 45 50%|Step 9 of 10, textures|Step 9 of 10, textures 13%|Step 9 of 10, textures 13%|Step 9 of 10, textures 100%|Step 9 of 10, textures 100%|Step 10 of 10, checking the result|Step 10 of 10, checking the result",
              string.Join("|", seen));
        Check("tile: the bar only grows and stays under 1 until done", fracs.Zip(fracs.Skip(1), (x, y) => y >= x).All(x => x) && fracs.Max() < 1f && fracs.Last() > 0.85f, string.Join(",", fracs.Select(f => f.ToString("0.000"))));
        Check("tile: the log's relay lines are unchanged by the step and count lines", r3.Tick(20).Count == 1 && r3.Tick(20).Count == 0);
        var words = new List<string> { TileText.BuildingTitle, TileText.LookingText, TileText.WaitingText };
        foreach (var p in TileText.Problems) { words.Add(TileText.Title(p)); words.Add(TileText.Text(p)); }
        var bad = words.Where(w => w.IndexOfAny(new[] { ';', '!', '\u00b7', '\u2022', '\u2013', '\u2014', '|' }) >= 0 || w.Contains("  ") || w != w.Trim()).ToList();
        Check("tile: no semicolons, exclamation marks, dots or bullets between words, dashes, or double spaces", bad.Count == 0, string.Join(" | ", bad));
        var longT = TileText.Problems.Select(TileText.Title).Concat(new[] { TileText.BuildingTitle }).Where(t => t.Length > TileText.TitleMax).ToList();
        var longX = TileText.Problems.Select(TileText.Text).Concat(new[] { TileText.WaitingText, TileText.Step(8, 10, "menu pictures and sounds", 0, 0) }).Where(t => t.Length > TileText.TextMax).ToList();
        Check($"tile: titles at most {TileText.TitleMax} letters, texts at most {TileText.TextMax}", longT.Count == 0 && longX.Count == 0, string.Join(" | ", longT.Concat(longX)));
        Check("tile: every problem has its own title and text", TileText.Problems.Select(TileText.Title).Distinct().Count() == TileText.Problems.Length &&
              TileText.Problems.Select(TileText.Text).Distinct().Count() == TileText.Problems.Length && TileText.Problems.All(p => TileText.Title(p) != TileText.BuildingTitle));
        Check("tile: a failed conversion's exit code names its case", Converter.ProblemFor(2) == Problem.NoH3VR && Converter.ProblemFor(8) == Problem.NoSpace &&
              Converter.ProblemFor(3) == Problem.ConvertFailed && Converter.ProblemFor(4) == Problem.ConvertFailed && Converter.ProblemFor(6) == Problem.ConvertFailed);
        foreach (var p in TileText.Problems) Console.WriteLine($"  tile {p}: {TileText.Title(p)} / {TileText.Text(p)}");

        // ---- the converter's command line
        string q = Converter.Quote(new[] { "-E", @"C:\My Games\RETUBED\x.py", @"D:\H3VR folder\", "a\"b", "" });
        Check("command line quoting", q == @"-E ""C:\My Games\RETUBED\x.py"" ""D:\H3VR folder\\"" ""a\""b"" """"", q);
        var ca = Converter.Arguments("x.py", @"C:\c.new-1", 42, @" ""D:\H3VR\"" ", true);
        Check("converter arguments", string.Join("|", ca) == @"-E|-s|-B|-u|-X|utf8|x.py|--out|C:\c.new-1|--progress|--no-previews|--no-lock|--parent-pid|42|--h3vr|D:\H3VR|--no-steam",
              string.Join("|", ca));
        Check("not found: the one error line", Converter.ErrorFor(2, new ProgressRelay(), null, "c").StartsWith("F45-Redux needs H3VR installed from Steam. It was not found."));

        Console.WriteLine($"setup test: {pass} passed, {fail} failed");
        return fail == 0 ? 0 : 1;
    }
}
