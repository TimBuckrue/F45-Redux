// Turns the extractor's output into a few readable log lines, without Unity or BepInEx types (tested in
// tools/tests/SetupTest.cs). The extractor, run with --progress, writes lines for the player that start with "@@F45 ":
//   @@F45 say <text>                         a step worth showing (where it looked for H3VR, what it found)
//   @@F45 warn <text>                        a warning worth showing
//   @@F45 stage <from> <to> <seconds> <name> a stage begins: percent at its start and end, its usual length
//   @@F45 step <n> <of> <name>               4.3.1: the same stage as step n of the run's steps (for the Hub's tile)
//   @@F45 count <done> <total>               4.3.1: items of the current step done so far (the textures), when known
//   @@F45 fail <text>                        why it stopped, in one sentence
//   @@F45 done <seconds>                     finished and verified
// Everything else it prints is detail for its own log file (extract_log.txt); the last lines are kept for an error.
// The log's progress lines estimate a percent from each stage's usual length; the Hub's tile shows only what was
// counted (Step, Steps, CountDone, CountTotal).
using System;
using System.Collections.Generic;
using System.Globalization;

namespace F45Redux
{
    internal sealed class ProgressRelay
    {
        internal enum Level { Info, Warning }

        internal struct Out
        {
            public Level Level;
            public string Text;
            public override string ToString() => Level + ": " + Text;
        }

        internal const string Tag = "@@F45 ";
        readonly double gap;                 // seconds between two progress lines at the least
        double begun = double.NaN, stageAt, from, to, expect, lastAt = double.NegativeInfinity;
        string stage;
        int lastPct = -1;
        bool stageShown = true;
        internal string Failure;             // the extractor's own reason, when it gave one
        internal double? DoneSeconds;
        // 4.3.1: counted progress for the Hub's tile: step n of Steps (0 before the first), and the step's items
        internal int Step, Steps, CountDone, CountTotal;
        internal string StepName;
        internal readonly List<string> Tail = new List<string>();

        internal ProgressRelay(double secondsBetweenLines = 2.0) { gap = secondsBetweenLines; }

        internal static string Clock(double seconds)
        {
            int s = Math.Max(0, (int)Math.Round(seconds));
            return s < 60 ? s + " s" : (s / 60) + " min " + (s % 60).ToString("00") + " s";
        }

        internal int Percent(double now)
        {
            if (stage == null) return 0;
            double f = expect > 0 ? Math.Min(0.95, Math.Max(0, (now - stageAt) / expect)) : 0;
            return (int)Math.Floor(from + (to - from) * f);
        }

        /// <summary>one line of the extractor's output, read at time now (seconds, any clock)</summary>
        internal List<Out> Line(string line, double now)
        {
            var outs = new List<Out>();
            if (double.IsNaN(begun)) begun = now;
            if (line == null) return outs;
            if (!line.StartsWith(Tag, StringComparison.Ordinal))
            {
                if (line.Trim().Length > 0)
                {
                    Tail.Add(line.TrimEnd());
                    if (Tail.Count > 15) Tail.RemoveAt(0);
                }
                return outs;
            }
            string rest = line.Substring(Tag.Length).TrimEnd();
            int sp = rest.IndexOf(' ');
            string verb = sp < 0 ? rest : rest.Substring(0, sp), arg = sp < 0 ? "" : rest.Substring(sp + 1);
            switch (verb)
            {
                case "say":
                    outs.Add(new Out { Level = Level.Info, Text = arg });
                    break;
                case "warn":
                    outs.Add(new Out { Level = Level.Warning, Text = arg });
                    break;
                case "fail":
                    Failure = arg;
                    break;
                case "done":
                    DoneSeconds = double.TryParse(arg, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : now - begun;
                    break;
                case "stage":
                    var p = arg.Split(new[] { ' ' }, 4);
                    if (p.Length == 4 &&
                        double.TryParse(p[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var a) &&
                        double.TryParse(p[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var b) &&
                        double.TryParse(p[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var e))
                    {
                        stage = p[3];
                        from = a;
                        to = b;
                        expect = e;
                        stageAt = now;
                        stageShown = false;
                        outs.AddRange(Tick(now));
                    }
                    break;
                case "step":
                    var q = arg.Split(new[] { ' ' }, 3);
                    if (q.Length == 3 && int.TryParse(q[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) &&
                        int.TryParse(q[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var of) && n > 0 && of >= n && n >= Step)
                    {
                        Step = n;
                        Steps = of;
                        StepName = q[2];
                        CountDone = CountTotal = 0;
                    }
                    break;
                case "count":
                    var c = arg.Split(' ');
                    if (c.Length == 2 && int.TryParse(c[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var done) &&
                        int.TryParse(c[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var total) && total > 0 && done >= 0 && done <= total &&
                        Step > 0 && done >= CountDone)
                    {
                        CountDone = done;
                        CountTotal = total;
                    }
                    break;
            }
            return outs;
        }

        /// <summary>called often (every frame or so): a progress line when one is due</summary>
        internal List<Out> Tick(double now)
        {
            var outs = new List<Out>();
            if (stage == null || DoneSeconds != null || Failure != null) return outs;
            int pct = Percent(now);
            // a line when the percent moved, a stage began, or (a slow PC past a stage's usual length) 10 s went by
            bool due = now - lastAt >= gap && (pct != lastPct || !stageShown || now - lastAt >= 10);
            if (!due) return outs;
            lastAt = now;
            lastPct = pct;
            stageShown = true;
            outs.Add(new Out { Level = Level.Info, Text = $"Converting the levels: {stage}, {pct}%, {Clock(now - begun)}" });
            return outs;
        }
    }
}
