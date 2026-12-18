// The extractor as a child process of the game: its command line, its output read on two threads, and the sentence
// for a failure. No Unity or BepInEx types, so tools/tests/ConvertTest.cs runs the same code outside the game.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;

namespace F45Redux
{
    internal sealed class Converter : IDisposable
    {
        readonly Queue<string> lines = new Queue<string>();
        readonly List<Thread> readers = new List<Thread>();
        Process p;

        /// <summary>RETUBED's Python runs the extractor isolated from the player's own Python setup: -E ignores PYTHON*
        /// variables, -s the user's site-packages, -B writes no .pyc files into the mod's folder, -X utf8 writes UTF-8 (paths with any letters in them), -u unbuffered</summary>
        internal static List<string> Arguments(string script, string tmp, int gamePid, string h3vr, bool noSteam)
        {
            var args = new List<string> { "-E", "-s", "-B", "-u", "-X", "utf8", script, "--out", tmp, "--progress", "--no-previews",
                                          "--no-lock", "--parent-pid", gamePid.ToString() };
            h3vr = h3vr?.Trim().Trim('"').TrimEnd('\\', '/');
            if (!string.IsNullOrEmpty(h3vr)) { args.Add("--h3vr"); args.Add(h3vr); }
            if (noSteam) args.Add("--no-steam");
            return args;
        }

        /// <summary>a Windows command line that gives back exactly these arguments</summary>
        internal static string Quote(IList<string> args)
        {
            var parts = new List<string>();
            foreach (var a in args)
            {
                if (a.Length > 0 && a.IndexOfAny(new[] { ' ', '\t', '"' }) < 0) { parts.Add(a); continue; }
                var sb = new StringBuilder("\"");
                int slashes = 0;
                foreach (char c in a)
                {
                    if (c == '\\') { slashes++; continue; }
                    sb.Append('\\', c == '"' ? slashes * 2 + 1 : slashes);
                    slashes = 0;
                    sb.Append(c);
                }
                sb.Append('\\', slashes * 2).Append('"');   // backslashes before the closing quote are doubled
                parts.Add(sb.ToString());
            }
            return string.Join(" ", parts.ToArray());
        }

        /// <summary>starts it at below-normal priority, so the game keeps its frame rate; throws when it cannot start</summary>
        internal void Start(string python, IList<string> args, string workingDir)
        {
            var psi = new ProcessStartInfo(python, Quote(args))
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                WorkingDirectory = workingDir,
                StandardOutputEncoding = new UTF8Encoding(false), StandardErrorEncoding = new UTF8Encoding(false),
            };
            p = new Process { StartInfo = psi };
            p.Start();
            try { p.PriorityClass = ProcessPriorityClass.BelowNormal; } catch (Exception) { }
            Read(p.StandardOutput);
            Read(p.StandardError);
        }

        void Read(StreamReader r)
        {
            var t = new Thread(() =>
            {
                try
                {
                    string s;
                    while ((s = r.ReadLine()) != null)
                        lock (lines) { if (lines.Count < 10000) lines.Enqueue(s); }
                }
                catch (Exception) { }
            }) { IsBackground = true, Name = "F45 converter output" };
            readers.Add(t);
            t.Start();
        }

        internal bool HasExited => p == null || p.HasExited;

        internal int ExitCode => p.ExitCode;

        internal bool TryRead(out string line)
        {
            lock (lines)
            {
                line = lines.Count > 0 ? lines.Dequeue() : null;
                return line != null;
            }
        }

        /// <summary>after it exited: waits until both output streams are read to their end</summary>
        internal void WaitForOutput()
        {
            p.WaitForExit();
            foreach (var t in readers) t.Join(2000);
        }

        internal void Kill()
        {
            try { if (p != null && !p.HasExited) p.Kill(); } catch (Exception) { }
        }

        public void Dispose()
        {
            try { p?.Dispose(); } catch (Exception) { }
        }

        internal const string Off = " F45-Redux is off for now. The game runs without it.";
        internal const string Ready = "F45-Redux is ready. Its levels are in the Hub's sandbox panel.";

        internal static string StartLine(string version, string why) =>
            $"F45-Redux {version}: {why}. Converting them from your H3VR install now, in the background. " +
            "This happens once and takes about two minutes. The game keeps starting meanwhile.";

        internal static string DoneLine(double seconds, long bytes, string cacheDir) =>
            $"Converted in {ProgressRelay.Clock(seconds)}. The levels take {bytes / 1048576} MB in {cacheDir}.";

        /// <summary>a line before the error, with what the extractor found out (where it looked for H3VR), or null</summary>
        internal static string DetailFor(int code, ProgressRelay relay) => code == 2 ? relay.Failure : null;

        /// <summary>4.3.1: what the Hub's tile says for a failed conversion (exit codes: see tools/extract_f45.py)</summary>
        internal static Problem ProblemFor(int code) => code == 2 ? Problem.NoH3VR : code == 8 ? Problem.NoSpace : Problem.ConvertFailed;

        /// <summary>the one error line for a failed conversion (exit codes: see tools/extract_f45.py)</summary>
        internal static string ErrorFor(int code, ProgressRelay relay, string keptLog, string cacheDir)
        {
            if (code == 2)
                return "F45-Redux needs H3VR installed from Steam. It was not found. Set its folder in the mod's settings (General.H3VRPath).";
            if (code == 8)
                return $"F45-Redux needs about 1 GB of free disk space for the levels it converts from H3VR, and the drive of {cacheDir} has less. " +
                       "Free some space, then start the game again.";
            string why = relay.Failure ?? "the converter stopped (exit code " + code + ")";
            return $"F45-Redux could not convert the levels from H3VR: {why}. " +
                   (keptLog != null ? $"Details are in {keptLog}." : "Details are in the lines above.");
        }
    }
}
