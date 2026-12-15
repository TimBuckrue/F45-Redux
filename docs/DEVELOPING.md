# Friendly 45 Range: for developers

Paths below are relative to this repository unless they start with `<RETUBED>`, the RETUBED folder with
`RETUBED.exe` in it.

## The parts

| Path | What it is |
| --- | --- |
| `src\*.cs` | The BepInEx 5 plugin. |
| `src\FirstRun.cs`, `src\CacheStore.cs`, `src\ProgressRelay.cs` | The first start. It finds the cache, runs the extractor, and relays its progress. |
| `src\Autotest*.cs` | The self-test and the benchmark. The release build leaves them out. |
| `tools\extract_friendly45.py`, `tools\f45x\` | The extractor. It runs on RETUBED's own Python. |
| `tools\build.py` | Compiles the plugin with RETUBED's compiler. |
| `tools\package.py` | Makes the players' zip. |
| `tools\install.py` | Installs a build by hand. |
| `tools\tests\` | Tests that run without the game. |
| `shaders_project\` | The Unity project that builds `friendly45_shaders.bundle`. |
| `notes\DESIGN.md` | The design notes. |

`cache\`, `build\`, `dist\`, and `notes\analysis\` are not in the repository. The cache is H3VR's content. Never
commit it or put it in a zip.

## Building

Use a RETUBED folder that has been set up once. It has the game in `recompdata\game`, BepInEx in
`recompdata\mods\BepInEx`, the compiler in `app\tools\roslyn`, and .NET in `app\dotnet`.

```
python tools\build.py --game <RETUBED>\recompdata\game --bepinex <RETUBED>\recompdata\mods\BepInEx --roslyn <RETUBED>\app\tools\roslyn --dotnet <RETUBED>\app\dotnet\dotnet.exe
```

This writes the developer build to `build\Friendly45Range.dll`. Add `--release` for the players' build in
`build\release`. It defines `RELEASE` and leaves out `src\Autotest*.cs`.

The shader bundle is built in Unity from `shaders_project\` into `build\friendly45_shaders.bundle`. See Revision 3.1 in
`notes\DESIGN.md`.

## Packaging

```
python tools\package.py
```

This writes `dist\TimBuckrue-Friendly_45_Range-<version>.zip`. The version comes from `Plugin.Version` in
`src\Plugin.cs`. The zip holds the release DLL, the shader bundle, the extractor, the README, and a `manifest.json`.
It refuses a DLL that is older than the sources, is not the release build, or has another version. The same files
always give the same zip.

The zip's name sets the author on RETUBED's Mods page. The manifest's name shows as "Friendly 45 Range". The DLL's
`[BepInPlugin]` gives the version, and `src\AssemblyInfo.cs` gives the description.

## Releasing

1. Change `Version` in `src\Plugin.cs`. Raise `MinExtractor` and `CacheFormat` too when the cache changes.
2. Build both DLLs, then run the tests.
3. Run `tools\package.py`.
4. Attach the zip from `dist\` to the GitHub release.

## Installing by hand

```
python tools\install.py --retubed <RETUBED>
```

This copies the developer build into `BepInEx\plugins\Friendly45Range`. Add `--release` for the release build and
`--extract` to make the cache now instead of at the next start. Run `--extract` with RETUBED's Python.

Before 4.0 the cache was in `BepInEx\plugins\Friendly45Range\cache`. The plugin and `install.py` move it to
`BepInEx\cache\Friendly45Range`. Installing the zip on the Mods page over a hand-installed copy deletes the old plugin
folder with its cache. Run `python tools\install.py --retubed <RETUBED> --move-cache` first to keep it.

## How the first start works

1. The plugin's `Awake` looks for the cache in `General.CachePath`, or in `BepInEx\cache\Friendly45Range`. That folder
   survives updates and removal of the mod, because the Mods page replaces or deletes only the plugin's own folder.
2. A good cache loads at once, as before 4.0. A cache is good when its `manifest.json` says complete, has the plugin's
   format and a new enough extractor, and lists files that are all there with their sizes.
3. Otherwise the plugin takes `Friendly45Range.lock` and starts the extractor on `<RETUBED>\app\python\python.exe`
   with `-E -s -B -u -X utf8 --progress --no-previews --no-lock --parent-pid <game>`. It writes to
   `Friendly45Range.new-<pid>` and stops by itself when the game ends.
4. The extractor's `@@F45` lines become log lines. A progress line comes at most every 2 seconds, and at least every
   10 seconds.
5. When the extractor succeeds, the new folder replaces the old cache. The plugin then patches the game, registers the
   levels, and adds them to a sandbox panel that is already open.
6. When it fails, the plugin writes one error line, keeps the extractor's log as `Friendly45Range.extract_log.txt`, and
   patches nothing.

A second game that finds the lock taken waits for it, then loads the finished cache. The lock is an open file, so a
crash cannot leave it stuck.

The extractor finds H3VR in this order.

1. `General.H3VRPath`, or `--h3vr`. A wrong folder is logged, and Steam is searched instead.
2. Steam's folder from the registry, `HKCU\Software\Valve\Steam\SteamPath` and then `HKLM\SOFTWARE\WOW6432Node\Valve\Steam\InstallPath`.
3. Every library in `steamapps\libraryfolders.vdf`, the one listing app 450540 first. In each library,
   `appmanifest_450540.acf` names the install folder.
4. `C:\Program Files (x86)\Steam` as a last guess.

A folder counts only when `h3vr_Data\globalgamemanagers` and `h3vr_Data\sharedassets0.assets` are in it. The
extractor then checks that the two scenes are in H3VR's scene list and compares the files with the build it was
verified against. Another build gives a warning, and the conversion goes on.

## The extractor by hand

```
<RETUBED>\app\python\python.exe tools\extract_friendly45.py [--h3vr <H3VR folder>] [--out <cache folder>]
```

Without `--out` it writes `cache\` here, or `BepInEx\cache\Friendly45Range` from an installed copy. It takes the lock,
so it refuses while the game is converting. `--verify-only --out <cache folder>` checks a cache. The full list of
options is at the top of the script.

## Tests

The tests run without the game. Some need parts of RETUBED, named in environment variables.

| Variable | What it is |
| --- | --- |
| `F45_RETUBED` | A RETUBED folder that has been set up once. The C# test uses its .NET, compiler, and game. |
| `F45_PYTHON` | RETUBED's `app\python\python.exe`, when it is not `F45_RETUBED`'s. |
| `F45_RECOMP` | RETUBED's source, with `release\modman.py` in it. |

```
python -m unittest discover -s tools\tests
```

- `test_find_h3vr.py` finds H3VR on made-up PCs with several drives and missing pieces.
- `test_setup.py` compiles `tools\tests\SetupTest.cs` with the plugin's cache and progress code and runs it on .NET.
  It covers missing, partial, old, damaged, and locked caches, moving an old cache, and the progress lines.
- `test_extractor.py` runs the extractor on RETUBED's Python as the plugin does. It checks the imports, H3VR not
  found, a wrong folder, the lock, and stopping with the game.
- `test_package.py` makes the zip, installs it with RETUBED's own mod manager into a temporary folder, and checks the
  name, version, author, and that it is not marked as made for H3VR.

`test\run_cache_test.py` checks a real cache with the plugin's own reading code.

## Self-test and benchmark

These are only in the developer build. Start the game with `-f45-autotest day` or `night`. Add
`-f45-autotest-out <folder>` and `-f45-autotest-return` if you like. It logs numbered checks and
`[Friendly45] autotest: N passed, M failed`, and saves pictures of the level. `-f45-autotest indoor` loads the game's
own Indoor Range instead, returns to the Hub, and quits.

`-f45-bench` with `-f45-autotest day` or `night` runs only the benchmark. It draws two eye views at a headset's
resolution from fixed spots and writes `F45_<level>_bench.csv` and `.json` beside the pictures. `-f45-bench-also` runs
it after the full self-test. The options are in the header of `src\AutotestBench.cs`.

`-f45-no-steam` makes the first start search only `General.H3VRPath`. It is for testing the "H3VR was not found" path
on a PC that has H3VR. It works in both builds.
