# F45-Redux

This mod brings two levels of the first game, H3VR, to H3VR2's sandbox in RETUBED. They are **Friendly 45 Range** by
day and **Spooky 45 Range** by night. Both appear in the Hub's sandbox panel next to the game's own levels.

It also adds H3VR's clay thrower, the **Thing Flinger**, to the Vendo in every sandbox level. It is in Tools and Toys,
in the Friendly 45 folder.

H3VR's six **flashlight attachments** are in the Vendo too, in Lasers and Lights. They snap to any Picatinny rail. They
go into pockets, quick belt slots, and inventory grids like the game's lasers.

<p align="center">
  <img src="docs/media/f45redux-reveal.webp" alt="The range by day with clay pots, the Vendo, a flashlight, and the Thing Flinger, then by night" width="720">
</p>

The mod contains no H3VR or H3VR2 content. **It builds the levels from your own copy of H3VR**. The converted levels stay
on your PC. They are H3VR's content, so do not share them.

## Download

[![Download the zip](https://img.shields.io/badge/Download-F45--Redux%20v4.3.0%20(zip%2C%20473%20KB)-2ea44f?style=for-the-badge&logo=github)](../../releases/download/v4.3.0/H3VR2-F45_Redux-4.3.0.zip)

## What you need

- [RETUBED 0.2.12 or newer](https://github.com/TimBuckrue/RETUBED).
- H3VR (Hot Dogs, Horseshoes & Hand Grenades), installed from Steam.
- About 1 GB of free disk space.

## Install

1. Download the `.zip` file from the [latest release](https://github.com/TimBuckrue/F45-Redux/releases/latest).
2. Open RETUBED's Mods page. Drop the zip on it, or press **Install...** and choose it.
3. Press **Play**.

Up to version 4.1 this mod was called Friendly 45 Range. If you have it, remove Friendly 45 Range on the Mods page.
F45-Redux stays off while it is there. Your settings and the converted levels carry over by themselves.

## The first start

The mod looks for H3VR and converts the two levels from it. This takes about two minutes on a fast PC, and it happens
only once. The game keeps starting while it works. The BepInEx console and `LogOutput.log` show each step and the
progress.

When it is done, the log says `F45-Redux is ready`. The levels are then in the Hub's sandbox panel. Later starts
skip this step.

If something is missing, the log has one error line that says what to do. The game then runs without the mod.

## Playing

Pick **Friendly 45 Range** or **Spooky 45 Range** in the Hub's sandbox panel. H3VR's item spawner is replaced by
H3VR2's Vendo, which stands where the kiosk stood. Leave a level with **Return To Hub** in the pause menu.

## Flashlights and the Thing Flinger

H3VR's six flashlights are in the Vendo's SpawnR, in Lasers and Lights. They mount on rails as the game's lasers do,
and they switch on and off. They go into pockets, quick belt slots, and inventory grids like the game's lasers.

<p align="center">
  <img src="docs/media/f45redux-spawnr-flashlights.webp" alt="The six flashlights in SpawnR's Lasers and Lights folder" width="720">
</p>

The Thing Flinger is H3VR's clay thrower. It is in SpawnR's Tools and Toys, in the Friendly 45 folder, in every
sandbox level. It stands in front of the Vendo, loaded with a clay pigeon, so START throws at once. Put something else
on its tray and press SCAN OBJECT to throw that.

<p align="center">
  <img src="docs/media/f45redux-spawnr-thing-flinger.webp" alt="The Thing Flinger's page in SpawnR" width="720">
</p>

## Settings

The settings are in `<RETUBED>\recompdata\mods\BepInEx\config\retubed.mods.f45redux.cfg`. Change them with the
game closed. RETUBED releases with plugin settings on the Mods page can change them there too. The three settings in
the F45-Redux Settings section are also on an **F45-Redux** page in the game's Configure app. Texture quality
follows RETUBED's own Texture Quality setting.

| Setting | Default | What it does |
| --- | --- | --- |
| General.H3VRPath | (empty) | H3VR's folder. Set it if the mod does not find H3VR through Steam. |
| General.CachePath | (empty) | Where the converted levels are kept. Empty means `BepInEx\cache\F45Redux`. |
| F45-Redux Settings.ShadowQuality | Medium | Ultra, High, Medium, or Turbo Potato, as H3VR names them. Turbo Potato has no shadows. H3VR's own default is High. |
| F45-Redux Settings.AmbientOcclusion | false | H3VR's "SSAO (CRAZY EXPENSIVE)" by day. |
| F45-Redux Settings.PostProcessing | H3VR | `H3VR` uses H3VR's color grading and bloom. `H3VR2` uses the game's own picture. |
| Graphics.LodMode | Full | `Full` uses H3VR's levels of detail for trees. `Lod0` always uses the most detailed models. |
| Graphics.LodDistanceScale | 1 | Above 1 keeps detailed trees further out. |
| Graphics.DrawDistance | 3000 | How far you can see, in meters. The scenery reaches 2.5 km. |
| Lighting.SunIntensity | 1 | Multiplies H3VR's sun by day. |
| Lighting.AmbientIntensity | 1 | Multiplies H3VR's ambient light by day. |
| Lighting.NightAmbient | 1 | Multiplies H3VR's ambient light at night. 1 is H3VR's own. |
| Lighting.NightMoon | 0 | A dim moon at night. H3VR has none, so 0 keeps it off. |
| Lighting.NightMoonShadows | false | Lets that moon cast shadows. |
| Audio.Ambience | H3VR | `H3VR` plays H3VR's ambient loop. `Game` plays H3VR2's forest. `Off` plays nothing. |
| Audio.AmbienceVolume | 0.7 | The volume of H3VR's loop. |
| Audio.EffectsVolume | 1 | The volume of H3VR's breaking and steel-ring sounds. |
| Gameplay.SteelTargets | true | H3VR's steel targets and props, with physics. |
| Gameplay.VaultItems | true | H3VR2 stand-ins for the guns and items on H3VR's tables. |
| Gameplay.BuildNavMesh | true | Lets Sosigs from the Vendo walk the range. |
| Gameplay.OwnVaultScenes | true | Vault scenes saved here belong to these levels. |
| Display.ShortGridDescription | true | The sandbox grid shows "Sandbox Scene" under the name, like the other levels. |
| Debug.ShadowDepthBiasTexels | 2.5 | Raise it if you see striped "acne" on sunlit ground. |
| Debug.ShadowNormalBiasTexels | 1.5 | Lower it if shadows look detached from their objects. |

A change made in the Configure app while you are in a level takes effect at once.

## Troubleshooting

- **The levels do not appear.** Open `<RETUBED>\recompdata\mods\BepInEx\LogOutput.log` and look for the error line
  from F45-Redux. It says what is wrong.
- **The log says F45-Redux is off for now and names Friendly 45 Range.** That is this mod's old version. Remove
  it on the Mods page, then start the game again.
- **H3VR was not found.** Set General.H3VRPath to the folder with `h3vr.exe` in it.
- **The conversion failed.** The details are in `BepInEx\cache\F45Redux.extract_log.txt`. Let Steam verify
  H3VR's files, then start the game again.
- **To convert the levels again,** close the game and delete the `BepInEx\cache\F45Redux` folder.
- **H3VR was updated.** The log warns when your H3VR is not the build the mod was made for. The levels are still
  converted. Report anything that looks wrong.
- **Shadow Quality and Ambient Occlusion are grayed out.** Your graphics card cannot run the mod's shaders. The log
  says why on the line with `shader bundle:`.
- **The level loads and sends you back to the Hub.** The log has a line with `building the level failed at`. Please
  report it with the log.
- **To remove the mod,** remove it on the Mods page. Then delete `BepInEx\cache\F45Redux` to free its space.
  Your saves are untouched.

## Differences from H3VR

The range in H3VR and in this mod:

<p align="center">
  <img src="docs/media/f45redux-comparison.webp" alt="The Friendly 45 Range in H3VR and in this mod, compared" width="720">
</p>

- **Shadows.** The mod draws real-time shadows over the finished picture, because H3VR2's shaders cannot cast or
  receive them. They follow H3VR's quality levels. Glass, water, smoke, and other see-through things get no shadows.
  Shiny surfaces in shadow are a little darker than in H3VR. The night level has no moon shadows unless you turn them
  on.
- **Ambient occlusion.** This is the mod's own effect with H3VR's settings, because H3VR's code cannot be shipped. It
  darkens corners and contact areas like H3VR's. It is not drawn at night, where it made no visible difference.
- **Steel targets.** They are lit as painted steel with H3VR's colors. As metal they rendered black in H3VR2.
- **Foliage.** The trees do not sway in the wind, and leaves do not let light through.
- **Ground.** H3VR blends four ground textures. Here the first one covers everything, and the other three are mixed
  over it where H3VR blends them. The textures stay sharp and the transitions stay soft.
- **Distant hills.** They use one texture tinted to the original's average color.
- **Post-processing.** H3VR's own color grading and bloom are used, with H3VR's values and in H3VR's order. Day and
  night use the same values, as in H3VR.
- **Sound.** H3VR's ambient loop plays. Gunshot echoes use H3VR2's outdoor forest tails. H3VR's reverb zone is not
  used. Breaking sounds play outside the game's mixer, so the game's volume sliders do not change them.
  Audio.EffectsVolume does.
- **Targets.** The steel plates use H3VR2's steel surface and Unity physics. They ring with H3VR's own hit sounds, as
  far and as delayed as in H3VR. The launcher built into the concrete pad and the extra steel stands are switched off
  in H3VR, so they are not here either.
- **Night.** The star sky, the ambient light, and the lamp over the item station are H3VR's own. The range is as dark
  as in H3VR. The lamp's light pool has a smooth round edge, and it casts no shadows.
- **Props.** H3VR's layout is rebuilt from your H3VR install. That includes clay pots, soda cans, wooden standees,
  steel rods, the gong, tables, the trash bin, the clay thrower, and clay pigeons. They break by H3VR's own rules,
  with H3VR's sounds and dust. You can pick them up and throw them, near or by distance grab. The trash bin deletes
  what you drop into it.
- **Items.** H3VR's guns, magazines, and ammunition on the tables are replaced by the nearest H3VR2 items. Magazines
  are loaded with the closest H3VR2 rounds. H3VR's lockable item platform and night-vision goggles have no H3VR2
  counterpart.
- **Clay thrower.** It works as in H3VR, with H3VR's own control panel. Point your hand's UI ray at a button and pull
  the trigger, or touch it. Put an object on its tray, press SCAN OBJECT, set it up, and press START or START NOW. H3VR2
  items can be thrown too. Grenades are not armed when thrown.
- **Vault scenes.** A vault scene you save in these levels refers to them. If you remove the mod, delete such saves in
  the vault first. Otherwise the vault cannot show their level.

## For developers

Building, packaging, tests, and the self-test are in [docs/DEVELOPING.md](docs/DEVELOPING.md). The design notes are
in [notes/DESIGN.md](notes/DESIGN.md).

## License

F45-Redux's own code is under the [MIT license](LICENSE). The levels and everything in them are made by RUST LTD. They are
not part of this repository or its downloads. The mod converts them from your own H3VR install.

## AI Use

AI was used heavily to speed up development. Some features pertaining to specific hardware remain untested, due to me not having the hardware available to test. Reports would be greatly appreciated.

**Models Used**:

- Claude Fable 5.2
- Claude Opus 5.5
