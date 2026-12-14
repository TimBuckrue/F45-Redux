# Friendly 45 Range for RETUBED

A BepInEx mod that adds H3VR's **Friendly 45 Range** (daytime) and **Spooky 45 Range** (nighttime) to H3VR2's sandbox,
as rebuilt for PC by RETUBED. Both levels appear in the Hub's sandbox panel next to the game's own levels, with the
thumbnails H3VR's main menu uses for them. H3VR's item spawner kiosk is replaced by H3VR2's Vendo, standing where the
kiosk stood. You leave a level through the pause menu's **Return To Hub**.

<p align="center">
  <img src="docs/media/friendly45-comparison.webp" alt="The Friendly 45 Range in H3VR and in this mod, compared" width="720">
</p>

The mod contains no H3VR or H3VR2 content. Its extractor converts the level from **your own H3VR install** into a
cache on your PC. That cache is H3VR's content: keep it to yourself and do not share it.

## Requirements

- RETUBED with mods turned on (launcher, Options), and the game started once with mods on so BepInEx is installed.
- H3VR (Hot Dogs, Horseshoes & Hand Grenades) installed from Steam. The extractor was verified against Steam build
  25002541; another build is not refused, but the extractor warns and you should check its report.
- About 700 MB of free disk space for the cache.

## Install

Use the Python that comes with RETUBED (it has everything the extractor needs):

```
<RETUBED>\app\python\python.exe Friendly45Range\tools\install.py --retubed <RETUBED>
```

This copies the plugin into `<RETUBED>\recompdata\mods\BepInEx\plugins\Friendly45Range`, then extracts the level from
H3VR into that folder's `cache` subfolder (about a minute). If Steam does not know where H3VR is, add
`--h3vr "<folder with h3vr_Data in it>"`.

By hand, the same thing is:

1. Copy `Friendly45Range.dll`, `friendly45_shaders.bundle`, `README.md`, and the `tools` folder into
   `<RETUBED>\recompdata\mods\BepInEx\plugins\Friendly45Range\`.
2. Run `<RETUBED>\app\python\python.exe <that folder>\tools\extract_friendly45.py`. It writes `<that folder>\cache`.

Start the game, go to the sandbox panel in the Hub, and pick **Friendly 45 Range** or **Spooky 45 Range**.

To remove the mod, delete the `Friendly45Range` folder. Your saves are untouched (see "Vault scenes" below).

## Settings

`<RETUBED>\recompdata\mods\BepInEx\config\retubed.mods.friendly45range.cfg` (created on the first start):

| Setting | Default | What it does |
| --- | --- | --- |
| General.CachePath | (empty) | Where the cache is; empty means the `cache` folder next to the DLL. |
| Graphics.LodMode | Full | `Full`: H3VR's levels of detail for trees. `Lod0`: always the most detailed models. |
| Graphics.LodDistanceScale | 1 | Above 1 keeps detailed trees further out. |
| Graphics.DrawDistance | 3000 | Camera far clip in meters (the scenery reaches 2.5 km). |
| Lighting.SunIntensity, AmbientIntensity | 1 | Multipliers for H3VR's sun and ambient light (day). |
| Gameplay.VaultItems | true | H3VR2 stand-ins for the guns and items H3VR lays out on the tables. |
| Lighting.NightAmbient | 1 | Multiplier for H3VR's night ambient light; 1 is H3VR's own. Replaces `NightAmbientIntensity` (no longer read). |
| Lighting.NightMoon | 0 | A dim, cool moon at night, which H3VR does not have; 0 keeps it off. Replaces `NightMoonIntensity` (no longer read). |
| Audio.Ambience | H3VR | `H3VR`: H3VR's own ambient loop. `Game`: H3VR2's forest ambience. `Off`. |
| Audio.AmbienceVolume | 0.7 | Volume of H3VR's loop. |
| Audio.EffectsVolume | 1 | Volume of H3VR's breaking and steel-ring sounds (clay pots, standees, soda cans, steel targets). |
| Gameplay.SteelTargets | true | H3VR's hanging steel plates swing on their chains when hit. |
| Gameplay.BuildNavMesh | true | Lets Sosigs spawned from the Vendo walk the range. |
| Gameplay.OwnVaultScenes | true | Vault scene saves made here belong to these levels. |
| Display.ShortGridDescription | true | The sandbox grid shows "Sandbox Scene" like the other levels; the level page shows H3VR's description. |
| Debug.FlatNormalMaps | true | Surfaces without a normal map of their own get a flat one so they are lit like the rest (off: the old, darker far ground, for comparison). |
| Friendly 45 Settings.ShadowQuality | High | Shadows in these levels, by H3VR's level names: Ultra (4 cascades, 320 m), High (2 cascades, 160 m), Medium (1 cascade, 80 m), Turbo Potato (no shadows). H3VR's Low and Potato also have no shadows; a config holding them reads as Turbo Potato. |
| Friendly 45 Settings.TextureQuality | Full Res | Full Res, Half Res, Quarter Res, or Eighth Res for this mod's own textures. The game's own textures are not affected. |
| Friendly 45 Settings.AmbientOcclusion | false | H3VR's "SSAO (CRAZY EXPENSIVE)" in Friendly 45. Not drawn in Spooky 45, where the night gives it nothing visible to darken. |
| Friendly 45 Settings.PostProcessing | H3VR | `H3VR`: H3VR's own color grading and bloom in these levels. `H3VR2`: the game's own picture. |
| Lighting.NightMoonShadows | false | Lets the night level's moon cast shadows (only with `NightMoon` above 0). H3VR's night has none from its sky, so it is off. |
| Debug.ShadowDepthBiasTexels, ShadowNormalBiasTexels | 2.5, 1.5 | How far shadows are pushed off the surfaces that cast them. Raise them if you see striped "acne" on sunlit ground; lower them if shadows look detached from their objects. |

The four Friendly 45 settings are also on a **Friendly 45** page in the in-game Configure app, after RETUBED's Recomp
pages. They only affect the Friendly 45 levels. A change made while you are in a level takes effect at once.

Real-time shadows and ambient occlusion are drawn with the mod's own shader file, `friendly45_shaders.bundle`, next to
the DLL. Without it, or if your graphics card cannot run it, their rows are grayed out and the levels look as they did
before (the log says why: look for `shader bundle:` in `LogOutput.log`).

## How props sit in the hand

The cans, clay pots, clay pigeons, and the small steel plate are held the same way every time, with a hand pose
borrowed from an H3VR2 item of similar shape: the can like H3VR2's juice glass, the pigeons and the plate by their edge
like H3VR2's plates, the pots by the rim (the same plate-edge grip, turned upright). The small steel plate can be held
by its edge from either face, whichever way your hand meets it, and the clay pots can also be held from the side
("palmed"), the way H3VR2 holds its bowls: fingers on the outer wall, thumb over the rim. The standees and the clay thrower have no single sensible grip, so they are held wherever your hand
takes them. The grips are built into the mod.

## Differences from H3VR

- **Real-time shadows** are drawn by the mod over the finished picture, because H3VR2's own shaders cannot cast or
  receive them. They follow H3VR's quality levels (map size, cascades, and distance). Glass, water, smoke, and other
  see-through things neither receive shadows nor show ambient occlusion. Shiny surfaces in shadow come out a little
  darker than in H3VR, and the sun's highlights a little stronger. The night level has no moon shadows unless you turn
  them on.
- **Ambient occlusion** is the mod's own effect with H3VR's settings, not H3VR's exact one (H3VR's code cannot be
  shipped). Like H3VR's, it darkens corners and contact areas as a whole. Distant hills get less of it. It is not
  drawn at night: the only light there is the Vendo's lamp, and it made no visible difference while costing frame time.
- **Steel targets** are lit as painted steel (non-metallic, H3VR's own colors and roughness). As metal they relied on
  reflections that do not reach H3VR2's shader in this level, and rendered black.
- **Simpler foliage.** No wind sway or leaf translucency; leaves are alpha-tested and two-sided.
- **Ground.** H3VR blends four tiling ground textures by vertex colors. Here H3VR's first ground texture covers
  everything at full resolution, and the other three are laid over it with a fine patchy mix whose amount follows
  H3VR's blend, so transitions are soft and the textures stay sharp.
- **Distant hills** use one texture tinted to the original's average color.
- **Post-processing.** With Post Processing set to H3VR (the default), H3VR's own color grading and bloom are used
  with H3VR's values, in H3VR's order (this needs the mod's shader file; without it, close approximate values are used).
  Day and night use the same values, as in H3VR.
- **Sound.** H3VR's ambient loop plays (or H3VR2's forest ambience); gunshot echoes use H3VR2's outdoor forest tails.
  H3VR's reverb zone is not used.
- **Targets.** The steel plates use H3VR2's steel surface (impact sound and sparks) and Unity physics; H3VR's paint
  hit marks and sounds are replaced by H3VR2's own. The older launcher built into the concrete pad and the extra steel
  stands are switched off in H3VR's own scene, so they are not here either (the Thing Flinger standing on the pad is).
- **Night.** The star sky, the ambient light, and the lamp over the item station are H3VR's own, so the range is as dark
  as in H3VR. The lamp hangs just in front of the Vendo, which stands where H3VR's item station was, and lights the
  ground there. Its light cookie and its soft shadows are not reproduced: its pool has a smooth round edge, and it
  casts no shadows. `NightMoon` adds a moon, which H3VR does not have.
- **Props and items.** H3VR's default layout is rebuilt from your H3VR install: clay pots, soda cans, wooden soldier
  standees, steel rods, the gong, folding tables, the trash bin, the clay thrower, and clay pigeons. The steel target stands
  H3VR ships switched off are not built (ExtraSteelStands setting). Clay pots, clay pigeons, the standees' parts, and
  soda cans follow H3VR's own breaking rules, read from your H3VR install: pots and pigeons shatter when shot, caught in
  an explosion, or dropped hard enough, with H3VR's sounds and dust; a standee's parts break off and fall; a can
  crumples and sprays, bursts open, or vanishes in a cloud of mist with a bang, depending on how hard it is hit. Pots,
  cans, pigeons, the small steel plate, the clay thrower, and the standees can be picked up and thrown with the game's
  hands, near or by distance grab (a standee stays where you let go of it, as in H3VR). H3VR held these props wherever
  you touched them; here most of them sit in the hand the same way every time (see "How props sit in the hand" above). The trash bin deletes what is
  dropped into it. H3VR's guns, magazines, and ammunition are replaced on the tables by
  the nearest H3VR2 items (VaultItems setting; the list is in `notes\DESIGN.md`); magazines and clips are loaded with the
  closest H3VR2 rounds, as many as H3VR stored (up to the magazine's capacity). H3VR's lockable item platform and
  night-vision goggles have no H3VR2 counterpart.
- **Clay thrower.** The orange Thing Flinger works as in H3VR, with H3VR's own control panel (its layout, buttons,
  labels, and fonts, read from your H3VR install) operated like any H3VR2 panel: point your hand's UI ray at a button
  and pull the trigger, or touch it. Put an object on the tray on top of the thrower (a clay pigeon from the table
  beside it, for example), press SCAN OBJECT, choose the launch elevation, velocity, spread, auto delete time, program
  length, wave size, and time between waves, then START (5-10 seconds delay) or START NOW. It throws copies of the
  scanned object from wherever the thrower stands and faces; they break, land, and disappear after the auto delete time
  as in H3VR. STOP ends a program; CLEAR TARGETS removes every copy at once. H3VR2 items (guns, magazines, rounds) can
  be scanned and thrown too (as fresh, empty items); grenades are not armed when thrown. The H3VR beeps and launch
  sound play; hovering a button plays H3VR2's own hover sound and a light haptic tick.
- **Steel targets** ring with H3VR's own hit sounds (the far gong, the plates, the rods), as far and as delayed as in
  H3VR, on top of H3VR2's own bullet-impact sound.
- **Breaking sounds** play through Unity's audio, not the game's FMOD mixer, so the game's volume sliders do not affect
  them (Audio.EffectsVolume does).
- **Vault scenes.** With OwnVaultScenes on, a vault scene you save in these levels refers to them. If you later remove
  the mod, the vault list cannot show that save's level (the game logs an error for it); delete it in the vault first.

## Troubleshooting

- **The levels do not appear.** Look in `<RETUBED>\recompdata\mods\BepInEx\LogOutput.log` for `Friendly 45 Range is
  inactive:`. It says why: no cache, an incomplete cache, or a damaged one. Run the extractor again.
- **The extractor cannot find H3VR.** Give `--h3vr "<folder with h3vr_Data in it>"`.
- **The extractor warns about the H3VR build.** H3VR was updated since the mod was made. Check
  `cache\report.json` and the images in `cache\previews`; if the level looks wrong, report it.
- **The level loads and sends you back to the Hub.** Building failed; `LogOutput.log` has a line starting
  `[Friendly45] ... building the level failed at`.
- **Check a cache without the game:** `python.exe tools\extract_friendly45.py --verify-only --out <cache folder>`.
- **Self-test (for developers):** start the game with `-f45-autotest day` (or `night`), optionally
  `-f45-autotest-out <folder>` and `-f45-autotest-return`. It logs numbered checks and
  `[Friendly45] autotest: N passed, M failed`, and saves pictures of the level. `-f45-autotest indoor` instead loads
  the game's own Indoor Range (nothing built), returns to the Hub, and quits, for comparing logs with a plain load.
  `-f45-bench` (with `-f45-autotest day` or `night`) runs only a benchmark instead: two eye views at a headset's
  resolution, from fixed spots and settings, written to `F45_<level>_bench.csv` and `.json` beside the pictures;
  `-f45-bench-also` runs it after the full self-test (options in the header of `src/AutotestBench.cs`).
