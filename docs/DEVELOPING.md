# F45-Redux: for developers

Paths below are relative to this repository unless they start with `<RETUBED>`, the RETUBED folder with
`RETUBED.exe` in it.

## The parts

| Path | What it is |
| --- | --- |
| `src\*.cs` | The BepInEx 5 plugin. |
| `src\FirstRun.cs`, `src\CacheStore.cs`, `src\ProgressRelay.cs` | The first start. It finds the cache, runs the extractor, and relays its progress. |
| `src\Rename.cs` | What carries over from the mod's old name, Friendly 45 Range. |
| `src\Lights.cs`, `src\VendoLights.cs`, `src\LightStorage.cs`, `tools\f45x\lights.py` | H3VR's flashlights in the Vendo and in the player's storage (4.3). |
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

From 4.3.1 the Hub's sandbox panel has one tile while the mod has no levels to show. During the conversion it shows the
step the extractor is on, from its `@@F45 step` lines, and the textures' percent from its `@@F45 count` lines. When the
levels are off it names the problem and the fix. The wording is in `src\TileText.cs`.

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
  name, converts a 4.2 cache again, and with `F45_FULL=1` it converts the levels.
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

`-f45-autotest lights` tests H3VR's flashlights in the Vendo, and the trees' wind mask kept in the cache. It checks the
Vendo's list in the Hub, loads the game's own
Indoor Range, draws the six icons, spawns each light through the Vendo, switches it on and off, attaches it to a rail of
a spawned M4A1 and detaches it, and holds one in a hand. It then compares each light's storage with the game's laser
Laser_Nstar, stores each one switched on in one of the player's pockets, saves while it is stored, and takes it out by
hand. It tries a quick belt slot and a storage grid when the game's content has a belt or a backpack for them, and
holsters the M4A1 with each light on it. It clears them, then spawns one in Spooky 45 Range, photographs its beam, and
leaves it in a pocket. It returns to the Hub, checks that nothing of them is left, and quits.

`-f45-bench` with `-f45-autotest day` or `night` runs only the benchmark. It draws two eye views at a headset's
resolution from fixed spots and writes `F45_<level>_bench.csv` and `.json` beside the pictures. `-f45-bench-also` runs
it after the full self-test. The options are in the header of `src\AutotestBench.cs`.

`-f45-stage <case>` replaces `-f45-autotest` with a test of the Hub's sandbox panel tile (`src\AutotestTile.cs`). It
photographs the tile and checks that its title and text are drawn whole, at a readable size, with no letter at the
tile's edges. The game draws a Hub panel only while the player's head is in the panel's `UIVolume`, so the test first
puts the player there, facing the panel, and waits until the game shows the panel. It logs
`[F45] tile test: N passed, M failed` and quits. Each case but `tiles` uses its own cache folder,
`BepInEx\cache\F45Redux-stage`, never `General.CachePath`.

| Case | What it does |
| --- | --- |
| `tiles` | Converts nothing. Shows each error tile in turn. |
| `missing-files` | A first start with the converter missing, as when the DLL was copied without its `tools` folder. |
| `no-h3vr` | A first start that does not search Steam, so H3VR is not found. Needs `-f45-tools`. |
| `convert` | A real first start. Photographs the progress each time it changes, then checks that the two levels took the tile's place. Needs `-f45-tools` and H3VR. |

`-f45-stage shot` and `-f45-stage reel`, with `-f45-autotest day`, load Friendly 45 and render showcase pictures instead
of testing (`src\AutotestShot.cs`, `src\AutotestReel.cs`). For the time of the render they raise the quality far above
the Ultra setting and put everything back afterwards. The values are written beside the pictures.

- `shot` renders six framings, each saved at 3840x2160 and 1920x1080. They put the Vendo in the left third and the red
  steel square at two thirds of the width. The poses are in `F45_shot_poses.txt`. `-f45-shot-pos x,y,z
  -f45-shot-look x,y,z -f45-shot-fov N` renders one pose again.
- `reel` renders a sequence of short camera moves with depth of field into `pictures\reel`. `-f45-reel-shot N`
  renders only shot N. `python tools\dev\make_reel.py <pictures>\reel` makes the GIF and the animated WebP with
  ffmpeg and gifsicle.

`-f45-tools <folder>` names the folder with `extract_f45.py`, this repository's `tools`, for a test copy that has the DLL
alone in its plugins folder.

`-f45-no-steam` makes the first start search only `General.H3VRPath`. It is for testing the "H3VR was not found" path
on a PC that has H3VR. It works in both builds.

## Hand pose files

A JSON file in `<BepInEx>\config\F45Redux\poses` replaces the hand pose of one group of grab points, for both hands.
The format is described at the top of `src\HandPoseFile.cs`. Only these names are read.

For each name, the pose used is the first of these that exists:
1. a good file of that name in `<BepInEx>\config\F45Redux\poses`, a player's or an author's own, reloaded live;
2. the mod's built-in pose of that name, from `poses\` in this repository;
3. the pose the mod computes (the pots' bodies) or the pose it borrows from one of the game's items (all others).

| File | Grab points | Built in | Without either |
| --- | --- | --- | --- |
| `ClayPotSmall_Body.json`, `ClayPotLarge_Body.json` | a pot held by its body (`F45 grip side R k`, `F45 grip side L k`) | yes | the pose the mod computes |
| `ClayPotSmall_Rim.json`, `ClayPotLarge_Rim.json` | a pot held by its rim (`F45 grip k`) | yes, the left hand | the borrowed plate pose |
| `SodaCanSarge_Grip.json` | the soda can (`F45 grip 0`) | no | the borrowed glass pose |
| `ClayPigeonSmall_Grip.json`, `ClayPigeonLarge_Grip.json` | a clay pigeon's edge (`F45 grip k`) | no | the borrowed plate pose |
| `SteelPlate10InchRound_Grip.json` | the small steel plate, both faces (`F45 grip k`, `F45 grip back k`) | no | the borrowed plate pose |
| `TacticalFlashlight_Grip.json`, `KlashLight_Grip.json` | the Tactical Flashlight and the Klashlight (`F45 grip`) | yes | the borrowed laser pose |
| `SureglowLight_Grip.json`, `CompactFlashlight1_Grip.json`, `CompactFlashlight2_Grip.json`, `ScoutFlashlight_Grip.json` | the SureGlow Light, Compact Flashlight 1 and 2, and the Scout Flashlight (`F45 grip`) | no | the borrowed laser pose |

- The mod reads a file when its grab points are made, and again when it changes. It checks four times a second while
  one of its levels is up, and while the flashlights are in a level. A hand that holds the prop shows the change at
  once.
- A borrowed pose belongs to one of the game's items and is shared with others, so it is never changed. With a file
  or a built-in pose, the group's grab points get a pose of their own. Deleting the file brings the built-in pose back,
  or the borrowed or computed one where there is none.
- A bad file is ignored with one line in the log. The pose stays as it was. When the file is bad from the start, the
  built-in pose is used, or the borrowed or computed one.
- A file's hold means the same on every grab point of its group. The copies around a prop are the first one turned
  about the prop's axis, and the plate's back face is the front one turned over. A pose made on any of them fits all.
- A file with only one hand gets the other one by mirroring. The mirror plane is the one the borrowed pose's own two
  hands use. For the pots' rims that is the pot's radial plane, the grab point's local x-y plane, not the game's default
  y-z plane. A file that has both hands is used as it is.
- The body grips' hold is relative to the grab points as the glove fit places them for the computed pose.
- `-f45-dump-poses` writes each name's pose without a file into `poses\builtin` when its first grab point is made: the
  built-in pose where there is one, else the computed or borrowed one, both hands, with a note saying which. The mod
  never reads that folder. Copy a file up into `poses` to start a change from it. It works in both builds.

### Built-in poses

The built-in poses are the files in `poses\` in this repository. `tools\build.py` embeds every `*.json` there in the
DLL, in both builds, as a resource `poses/<name>.json`. Nothing extra is installed. To add one, put the file in `poses\`
with one of the names above and build again. The build checks each file first, the way the plugin reads it: a known
name, valid JSON, `"format": 1`, at least one hand, a hold, known bone names, rotations of unit length, and positions
in range. A bad file stops the build. At run time the plugin reads them once at start and logs one line that names
them. One that still cannot be read gets one warning and is not used.

A built-in pose is applied exactly as a file of the same name in the config folder would be. It is parsed by the same
`HandPoseFile.TryParse`, with the group's mirror plane for a file with one hand, and copied into the same pose asset.
The glove fit keeps placing the pots' body grab points from the computed pose, as it does with a file, so the grab
points stay where they are.

### For other plugins

`src\PoseFiles.cs` also has public `Folder`, `FileFor(GrabPoint)`, `Subjects()`, `Counterpart(GrabPoint)`, and
`MirrorAxis(GrabPoint)`. Any other plugin can read from them which file a grab point reads, which props have grab
points, which grab point the other hand uses, and the local axis of the mirror plane through a grab point, without a
reference to this mod.

It also has public `Builds(string)`, `Build(string)`, and `Release(GameObject)`. They build one of this mod's objects
for another plugin that asks, for example to look at its grab points. The flashlights have no prefab, so this is the
only way to get one without spawning it. `Builds` is true for a flashlight's item reference id
(`extref://friendly45.retubed/Item/Light_<ItemID>`). `Build` returns that light, in any level, the Hub too. It loads the
flashlights' parts first if the level has none yet, as a spawn does, and returns null until they are in. The light is
switched off and inactive, so it is never drawn and has no physics. It is in no list of the Vendo's, the save's, or the
mod's. Its `F45 grip` has the pose a held light has: the file's, else the built-in one, else the borrowed laser pose. It is destroyed with the
level, or by `Release`. A file saved for its grip is applied to every light at once, as any change to the file is.

A pot's body grab points come in pairs, `F45 grip side R k` and `F45 grip side L k`. The two are mirror images, and
all 16 copies of a hand share one frame. So a body file's hold means the same on every point of that hand, and a file
with only the right hand gives the left one by the game's own mirror rule, with no conversion.
