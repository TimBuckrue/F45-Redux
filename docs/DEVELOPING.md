# F45-Redux: for developers

Paths below are relative to this repository unless they start with `<RETUBED>`, the RETUBED folder with
`RETUBED.exe` in it.

## The parts

| Path | What it is |
| --- | --- |
| `src\*.cs` | The BepInEx 5 plugin. |
| `src\FirstRun.cs`, `src\CacheStore.cs`, `src\ProgressRelay.cs` | The first start. It finds the cache, runs the extractor, and relays its progress. |
| `src\Rename.cs` | What carries over from the mod's old name, Friendly 45 Range. |
| `src\Autotest*.cs` | The self-test and the benchmark. The release build leaves them out. |
| `tools\extract_f45.py`, `tools\f45x\` | The extractor. It runs on RETUBED's own Python. |
| `tools\build.py` | Compiles the plugin with RETUBED's compiler. |
| `tools\package.py` | Makes the players' zip. |
| `tools\install.py` | Installs a build by hand. |
| `tools\tests\` | Tests that run without the game. |
| `shaders_project\` | The Unity project that builds `f45redux_shaders.bundle`. |
| `notes\DESIGN.md` | The design notes. |

`cache\`, `build\`, `dist\`, and `notes\analysis\` are not in the repository. The cache is H3VR's content. Never
commit it or put it in a zip.

## Building

Use a RETUBED folder that has been set up once. It has the game in `recompdata\game`, BepInEx in
`recompdata\mods\BepInEx`, the compiler in `app\tools\roslyn`, and .NET in `app\dotnet`.

```
python tools\build.py --game <RETUBED>\recompdata\game --bepinex <RETUBED>\recompdata\mods\BepInEx --roslyn <RETUBED>\app\tools\roslyn --dotnet <RETUBED>\app\dotnet\dotnet.exe
```

This writes the developer build to `build\F45Redux.dll`. Add `--release` for the players' build in
`build\release`. It defines `RELEASE` and leaves out `src\Autotest*.cs`.

The shader bundle is built in Unity from `shaders_project\` into `build\f45redux_shaders.bundle`. See Revision 3.1 in
`notes\DESIGN.md`. Up to 4.1 the file was `friendly45_shaders.bundle`. Only its name changed. The shaders in it keep
their names, `Hidden/Friendly45/*`, and the plugin finds them by those names.

## Packaging

```
python tools\package.py
```

This writes `dist\H3VR2-F45_Redux-<version>.zip`. The version comes from `Plugin.Version` in
`src\Plugin.cs`. The zip holds the release DLL, the shader bundle, the extractor, the README, and a `manifest.json`.
It refuses a DLL that is older than the sources, is not the release build, or has another version. The same files
always give the same zip.

RETUBED's mod manager reads the zip's name as Author-Name-Version, split at the hyphens, so the name part is `F45_Redux`
with an underscore. The Mods page shows the manifest's name, "F45-Redux", and installs into `plugins\H3VR2-F45-Redux`,
the zip's author and the manifest's name. A manifest name with an underscore would show as "F45 Redux". The DLL's
`[BepInPlugin]` gives the version, and `src\AssemblyInfo.cs` gives the description and the author.

## Releasing

1. Change `Version` in `src\Plugin.cs`. Raise `MinExtractor` and `CacheFormat` too when the cache changes.
2. Build both DLLs, then run the tests.
3. Run `tools\package.py`.
4. Attach the zip from `dist\` to the GitHub release.

## The name

Up to 4.1 the mod was Friendly 45 Range, with the plugin GUID `retubed.mods.friendly45range`. From 4.2 it is F45-Redux,
`retubed.mods.f45redux`. The two levels keep their H3VR names. At start the plugin checks for the old name. Each step
below writes one log line when it acts, and never an error.

- A copy under the old name is still in `BepInEx\plugins` (`Friendly45Range.dll` in any folder, or the old GUID among
  the loaded plugins). BepInEx loads both, and both would register the levels. F45-Redux stays off with one warning
  that names the folder, and touches none of the old copy's files.
- `config\retubed.mods.friendly45range.cfg` becomes `retubed.mods.f45redux.cfg` when the new file is not there. BepInEx
  reads the config in the plugin's constructor, before `Awake`, so `Awake` moves the file and reads it again.
- The values in `[Friendly 45 Settings]` move to `[F45-Redux Settings]`.
- `BepInEx\cache\Friendly45Range`, with its `.extract_log.txt`, becomes `BepInEx\cache\F45Redux`, unless
  `General.CachePath` is set. Its `.lock` is deleted. It is a rename on the same drive, so nothing is converted again.

The scene guids and the content ids (`extref://friendly45.retubed/...`) keep the old name, because vault scene saves
refer to the levels by them. The shader names keep it too, because they are built into the shader bundle.

## Installing by hand

```
python tools\install.py --retubed <RETUBED>
```

This copies the developer build into `BepInEx\plugins\F45Redux`. Add `--release` for the release build and
`--extract` to make the cache now instead of at the next start. Run `--extract` with RETUBED's Python.

Before 4.0 the cache was in `BepInEx\plugins\Friendly45Range\cache`, and in 4.0 and 4.1 in
`BepInEx\cache\Friendly45Range`. The plugin and `install.py` move either to `BepInEx\cache\F45Redux`. Removing a
hand-installed 3.x copy deletes its plugin folder with its cache. Run
`python tools\install.py --retubed <RETUBED> --move-cache` first to keep it. `install.py` refuses while a copy under the
old name is in `BepInEx\plugins`.

## How the first start works

1. The plugin's `Awake` looks for the cache in `General.CachePath`, or in `BepInEx\cache\F45Redux`. That folder
   survives updates and removal of the mod, because the Mods page replaces or deletes only the plugin's own folder.
2. A good cache loads at once, as before 4.0. A cache is good when its `manifest.json` says complete, has the plugin's
   format and a new enough extractor, and lists files that are all there with their sizes.
3. Otherwise the plugin takes `F45Redux.lock` and starts the extractor on `<RETUBED>\app\python\python.exe`
   with `-E -s -B -u -X utf8 --progress --no-previews --no-lock --parent-pid <game>`. It writes to
   `F45Redux.new-<pid>` and stops by itself when the game ends.
4. The extractor's `@@F45` lines become log lines. A progress line comes at most every 2 seconds, and at least every
   10 seconds.
5. When the extractor succeeds, the new folder replaces the old cache. The plugin then patches the game, registers the
   levels, and adds them to a sandbox panel that is already open.
6. When it fails, the plugin writes one error line, keeps the extractor's log as `F45Redux.extract_log.txt`, and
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
<RETUBED>\app\python\python.exe tools\extract_f45.py [--h3vr <H3VR folder>] [--out <cache folder>]
```

Without `--out` it writes `cache\` here, or `BepInEx\cache\F45Redux` from an installed copy. It takes the lock,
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
  It covers missing, partial, old, damaged, and locked caches, moving an old cache, the progress lines, and what
  carries over from the old name: the cache, the config file, and finding an old copy.
- `test_convert.py` runs the first start outside the game with the plugin's own classes. It moves a cache of the old
  name, and with `F45_FULL=1` it converts the levels.
- `test_extractor.py` runs the extractor on RETUBED's Python as the plugin does. It checks the imports, H3VR not
  found, a wrong folder, the lock, and stopping with the game.
- `test_package.py` makes the zip, installs it with RETUBED's own mod manager into a temporary folder, and checks the
  name, version, author, folder, and that it is not marked as made for H3VR.

`test\run_cache_test.py` checks a real cache with the plugin's own reading code.

## Self-test and benchmark

These are only in the developer build. Start the game with `-f45-autotest day` or `night`. Add
`-f45-autotest-out <folder>` and `-f45-autotest-return` if you like. It logs numbered checks and
`[F45] autotest: N passed, M failed`, and saves pictures of the level. `-f45-autotest indoor` loads the game's
own Indoor Range instead, returns to the Hub, and quits.

`-f45-autotest flinger` tests the Thing Flinger in the Vendo. It checks the Vendo's list in the Hub, loads the game's own
Indoor Range, spawns a Thing Flinger through the Vendo, throws and breaks a clay pigeon, clears it, spawns another, returns
to the Hub, checks that nothing of it is left, and quits.

`-f45-bench` with `-f45-autotest day` or `night` runs only the benchmark. It draws two eye views at a headset's
resolution from fixed spots and writes `F45_<level>_bench.csv` and `.json` beside the pictures. `-f45-bench-also` runs
it after the full self-test. The options are in the header of `src\AutotestBench.cs`.

`-f45-no-steam` makes the first start search only `General.H3VRPath`. It is for testing the "H3VR was not found" path
on a PC that has H3VR. It works in both builds.
