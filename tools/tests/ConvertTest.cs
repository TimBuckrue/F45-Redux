// The first start outside the game: the plugin's own CacheStore, Converter, and ProgressRelay run the bundled extractor
// on RETUBED's Python, exactly as FirstRun.cs does in the game (minus Unity), and print the lines the BepInEx log
// would get. Run by test_convert.py.
//   dotnet ConvertTest.dll <python.exe> <extract_f45.py> <BepInEx folder> [--h3vr <folder>] [--no-steam] [--expect <exit code>]
using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using F45Redux;

static class ConvertTest
{
    static readonly Stopwatch clock = Stopwatch.StartNew();

    static void Log(string level, string text) => Console.WriteLine($"[{clock.Elapsed.TotalSeconds,6:0.0} s] [{level,-7}:F45-Redux] {text}");

    static int Main(string[] args)
    {
        string python = args[0], script = args[1], bep = args[2], h3vr = null;
        bool noSteam = false;
        int expect = 0;
        for (int i = 3; i < args.Length; i++)
        {
            if (args[i] == "--h3vr") h3vr = args[++i];
            else if (args[i] == "--no-steam") noSteam = true;
            else if (args[i] == "--expect") expect = int.Parse(args[++i]);
        }
        string cache = Path.Combine(bep, "cache", "F45Redux");
        string[] oldPlaces = { Path.Combine(bep, "plugins", OldName.Folder, "cache") };
        string renamed = Path.Combine(bep, "cache", OldName.Folder);

        // Awake: FirstRun.Start
        string why;
        using (var held = CacheStore.TryLock(cache))
        {
            if (held != null)
            {
                if (CacheStore.MoveRenamed(renamed, cache, out var whyNot) == CacheStore.Renamed.Moved)
                    Log("Info", $"Moved the converted levels from {renamed} to {cache}, where updates of the mod keep them.");
                else if (whyNot != null) Log("Warning", $"The converted levels in {renamed} could not be moved to {cache} ({whyNot}). They are made again instead.");
                var from = CacheStore.Migrate(cache, oldPlaces, m => Log("Warning", m));
                if (from != null) Log("Info", $"Moved the converted levels from {from} to {cache}, where updates of the mod keep them.");
            }
            why = CacheStore.Check(cache, 8, "2.11.1", out _);
        }
        if (why == null)
        {
            Log("Info", "the cache is good: the levels come on at once");
            return expect == 0 ? 0 : 1;
        }
        Log("Info", Converter.StartLine("4.3.0", why));

        // the coroutine: FirstRun.Run and Convert
        using (var held = CacheStore.TryLock(cache))
        {
            if (held == null) { Console.WriteLine("FAIL the lock is taken"); return 1; }
            CacheStore.CleanLeftovers(cache);
            int pid = Process.GetCurrentProcess().Id;
            string tmp = CacheStore.TempDir(cache, pid);
            var relay = new ProgressRelay(2.0);
            var conv = new Converter();
            conv.Start(python, Converter.Arguments(script, tmp, pid, h3vr, noSteam), Path.GetDirectoryName(script));
            double t0 = clock.Elapsed.TotalSeconds;
            string lastTile = null;
            while (true)
            {
                bool exited = conv.HasExited;
                while (conv.TryRead(out var line))
                    foreach (var o in relay.Line(line, clock.Elapsed.TotalSeconds - t0)) Log(o.Level.ToString(), o.Text);
                // 4.3.1: what the Hub's tile would say, each time it changes
                string tile = TileText.Step(relay.Step, relay.Steps, relay.StepName, relay.CountDone, relay.CountTotal);
                if (tile != lastTile) Console.WriteLine($"tile: {tile} | {TileText.Done(relay.Step, relay.Steps, relay.CountDone, relay.CountTotal):0.000}");
                lastTile = tile;
                if (exited) break;
                foreach (var o in relay.Tick(clock.Elapsed.TotalSeconds - t0)) Log(o.Level.ToString(), o.Text);
                Thread.Sleep(250);
            }
            conv.WaitForOutput();
            while (conv.TryRead(out var line))
                foreach (var o in relay.Line(line, clock.Elapsed.TotalSeconds - t0)) Log(o.Level.ToString(), o.Text);
            int code = conv.ExitCode;
            conv.Dispose();
            if (code != 0)
            {
                string kept = cache + ".extract_log.txt";
                var log = Path.Combine(tmp, "extract_log.txt");
                if (File.Exists(log)) File.Copy(log, kept, true); else kept = null;
                try { Directory.Delete(tmp, true); } catch (Exception) { }
                if (Converter.DetailFor(code, relay) is string detail) Log("Info", detail);
                else if (code != 8) foreach (var t in relay.Tail) Log("Info", "  converter: " + t);
                Log("Error", Converter.ErrorFor(code, relay, kept, cache) + Converter.Off);
                Console.WriteLine($"exit code {code}");
                return code == expect ? 0 : 1;
            }
            CacheStore.Commit(tmp, cache);
            why = CacheStore.Check(cache, 8, "2.11.1", out var man);
            if (why != null) { Log("Error", "F45-Redux converted the levels, but the result could not be used: " + why); return 1; }
            Log("Info", Converter.DoneLine(relay.DoneSeconds ?? clock.Elapsed.TotalSeconds - t0, man.total_bytes, cache));
            Log("Message", Converter.Ready);
            bool clean = !Directory.Exists(tmp) && !Directory.Exists(cache + ".old");
            Console.WriteLine(clean ? "no leftovers" : "FAIL leftovers");
            return expect == 0 && clean ? 0 : 1;
        }
    }
}
