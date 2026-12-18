// 4.3.1: what the Hub's sandbox panel tile says while the mod has no levels to show: the conversion's progress, or
// why the levels are off and how to fix it. One short title and one short text per case. No Unity or BepInEx types,
// so tools/tests/SetupTest.cs checks the wording rules and lengths outside the game. src\BuildingTile.cs draws it.
using System.Globalization;

namespace F45Redux
{
    /// <summary>why the mod has no levels to show (None: converting, or the levels are on)</summary>
    internal enum Problem { None, MissingFiles, OldCopy, NoPython, NoH3VR, NoSpace, CacheFolder, ConvertFailed, NotStarted }

    internal static class TileText
    {
        internal const string BuildingTitle = "Building F45-Redux";
        internal const string LookingText = "Looking for H3VR";
        internal const string WaitingText = "Waiting for another copy of the game";

        // the title's room: the game's own tiles show about 16 bold letters at full size, and the title shrinks to fit
        // one line; the text: the game's longest grid text is two lines of about 35 letters ("Test your skills and
        // compete on the leaderboards", 48)
        internal const int TitleMax = 26, TextMax = 72;

        internal static readonly Problem[] Problems =
            { Problem.MissingFiles, Problem.OldCopy, Problem.NoPython, Problem.NoH3VR, Problem.NoSpace, Problem.CacheFolder, Problem.ConvertFailed, Problem.NotStarted };

        internal static string Title(Problem p)
        {
            switch (p)
            {
                case Problem.MissingFiles: return "F45-Redux is missing files";
                case Problem.OldCopy: return "Old version installed";
                case Problem.NoPython: return "RETUBED needs an update";
                case Problem.NoH3VR: return "H3VR was not found";
                case Problem.NoSpace: return "Not enough disk space";
                case Problem.CacheFolder: return "Cache folder not empty";
                case Problem.ConvertFailed: return "Converting H3VR failed";
                case Problem.NotStarted: return "F45-Redux could not start";
                default: return BuildingTitle;
            }
        }

        internal static string Text(Problem p)
        {
            switch (p)
            {
                case Problem.MissingFiles: return "Close the game, then drop the F45-Redux zip on RETUBED's Mods page.";
                case Problem.OldCopy: return "Remove " + OldName.Title + " on the Mods page, then restart the game.";
                case Problem.NoPython: return "F45-Redux needs RETUBED 0.2.15 or newer.";
                case Problem.NoH3VR: return "Install H3VR from Steam, or set General.H3VRPath, then restart the game.";
                case Problem.NoSpace: return "F45-Redux needs about 1 GB free. Free some space, then restart the game.";
                case Problem.CacheFolder: return "Set General.CachePath to an empty folder, then restart the game.";
                case Problem.ConvertFailed: return "Restart the game to try again. Details are in the BepInEx log.";
                case Problem.NotStarted: return "Look for an F45-Redux update. Details are in the BepInEx log.";
                default: return LookingText;
            }
        }

        /// <summary>the conversion's line: "Step 3 of 10, Friendly 45", or with a count the extractor reported for its
        /// step, "Step 9 of 10, textures 42%" (done over total, never 100 before the step's last item)</summary>
        internal static string Step(int step, int steps, string name, int done, int total)
        {
            if (step <= 0 || steps <= 0) return LookingText;
            string s = "Step " + step.ToString(CultureInfo.InvariantCulture) + " of " + steps.ToString(CultureInfo.InvariantCulture) + ", " + StepName(name);
            if (total > 0 && done >= 0)
            {
                int pct = (int)((long)System.Math.Min(done, total) * 100 / total);
                s += " " + pct.ToString(CultureInfo.InvariantCulture) + "%";
            }
            return s;
        }

        /// <summary>the step's name on the tile: the extractor's own, but the two levels by their names, at the owner's
        /// wish ("the day level" is "Friendly 45", "the night level" "Spooky 45"). The log's progress lines keep the
        /// extractor's names.</summary>
        internal static string StepName(string name)
        {
            switch (name)
            {
                case "the day level": return "Friendly 45";
                case "the night level": return "Spooky 45";
                default: return name;
            }
        }

        /// <summary>how much of the conversion is done, from the steps finished (and the count inside the current one):
        /// 0 before the first step, below 1 until the converter has finished</summary>
        internal static float Done(int step, int steps, int done, int total)
        {
            if (step <= 0 || steps <= 0) return 0f;
            double inStep = total > 0 && done >= 0 ? System.Math.Min(done, total) / (double)total : 0;
            double f = (step - 1 + inStep) / steps;
            return (float)System.Math.Max(0, System.Math.Min(f, (steps - 0.5) / steps));
        }
    }
}
