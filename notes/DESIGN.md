# F45-Redux for RETUBED: design notes

Up to 4.1 the mod was called Friendly 45 Range. The revisions below keep the names of their time. See Revision 4.2,
"The name".

Status: extractor, cache, plugin, offline tests done; **never run in the game** (by rule). Read "What to look at first"
before the first real run.

## Layout

| Path | What |
| --- | --- |
| `src\*.cs` | the BepInEx 5 plugin (30 files; 3.1 added `Shading.cs`, `PostFx.cs`, `AutotestShading.cs`; 3.2 `AutotestGripChoice.cs`; 3.3 `AutotestNight.cs`) |
| `shaders_project\` | 3.1: a minimal Unity 6000.3.3f1 project (plain files) that builds the mod's own shader bundle in batch mode; see Revision 3.1 |
| `tools\extract_f45.py` | the extractor (CLI); library in `tools\f45x\` |
| `tools\build.py` | compiles the plugin with RETUBED's bundled Roslyn against a game's Managed folder and BepInEx |
| `tools\install.py` | developers: copies a build into `<RETUBED>\recompdata\mods\BepInEx\plugins\F45Redux`, moves an old cache (4.0, 4.2) |
| `tools\package.py` | 4.0: the players' zip, `dist\H3VR2-F45_Redux-<version>.zip`, from the release build |
| `src\FirstRun.cs`, `src\CacheStore.cs`, `src\Converter.cs`, `src\ProgressRelay.cs` | 4.0: the first start (see Revision 4.0) |
| `src\Rename.cs` | 4.2: what carries over from the old name (see Revision 4.2) |
| `tools\tests\` | 4.0: tests without the game (finding H3VR, cache states, the first start outside Unity, the zip) |
| `build\F45Redux.dll` | the compiled plugin; `build\f45redux_shaders.bundle` and its report once the lead has built it |
| `test\CacheTest.cs`, `test\run_cache_test.py` | the plugin's cache-reading code run over a real cache on .NET, outside Unity |
| `cache\` | extracted H3VR content (this PC only; never distribute); `cache\previews\` offline images |
| `notes\analysis\` | the scripts and dumps used to establish the facts below (dev only; contain H3VR/H3VR2 object names) |

Distributable (4.0: the zip `tools\package.py` makes): the release build of `F45Redux.dll`,
`f45redux_shaders.bundle` (3.1: the mod's own compiled shaders, no H3VR or Unity shader source),
`tools\extract_f45.py` and `tools\f45x\*.py` (no content), `README.md`, and a `manifest.json`. The only authored
"recipe" data shipped is in code: the PMat -> SurfaceMaterialDef table and name-based surface guesses
(`tools\f45x\extract.py`), the Footlong Standard keyword sets and render-state floats (`src\Materials.cs`), the list of
Indoor Range objects to switch off (`src\LevelBuilder.cs`), and the build hashes (`tools\f45x\source.py`). Every
coordinate, texture, mesh, color, and text is computed from the player's install at extraction time.

## How it works

### Registration (src/Registration.cs)
- The sandbox panel lists `ContentLoadManager.GetAssetsOfType<SceneDef>()` where `GameMode == Sandbox && ShowInMainMenu`
  (SandboxPanel.Awake, verified in `port\src`). On `ContentLoadManager.InitializationComplete` (fires at once if already
  up, and after any re-init) the plugin creates two `SceneDef`s and adds them by reflection to the private
  `ReferencableAssetsByType` (listing) and `ReferencableAssetsByExtRef` (so `ExternalReference<SceneDef>`s resolve: the
  grinder passes one). RefIds `extref://friendly45.retubed/Scene/Friendly45_Day|Night` (module names need a dot).
- Each def has its **own** scene guid (MD5 of the plugin id of 1.0 to 4.1 + variant, kept in 4.2) mapped in the private `AssetsByGuid` to the
  **same** `AssetLoadData` as the Indoor Range (`9970b863...`). `LoadSceneBundleAsync`/`ReleaseSceneBundle` therefore
  load and ref-count the Indoor Range bundle exactly as for the game's own level, while the vault's scene panel, which
  compares guids (VaultSceneLoadPanel), keeps scene saves of these levels apart from the Indoor Range's.
- Names, descriptions, and thumbnails are H3VR's own main-menu definitions (`ScenesDef_Friendly46`,
  `ScenesDef_Spooky45` in sharedassets0, read from raw bytes: H3VR files have no script type trees), extracted.
  H3VR calls the night level "Spooky 45 Range"; that name is kept (the owner's "Friendly 45 nighttime").
- A Harmony postfix on `SandboxGridItem.SetScene` shows "Sandbox Scene" in the grid like the other levels (the long
  H3VR text stays on the level page). Config: Display.ShortGridDescription.

### Loading and building (src/LevelBuilder.cs)
- Harmony prefix on `FLSceneManager.SceneTransitionAsync(SceneDef, ...)`: if the def is ours, the cache files start
  loading on a background thread while the game loads the scene bundle.
- `SceneManager.sceneLoaded` (Single): `FLSceneManager._currentScene`/`_loadingScene` (reflection) tells which def was
  loaded. A `LevelBuilder` object is created in the scene and runs a time-sliced coroutine (30 ms slices) while the view
  is held black (`ViewFade.FadeToColor`) and the player frozen (`DisableAllPhysics`, `disableAllMovement`):
  1. switch off the Indoor Range's own content before its objects' `Start`: roots `Lighting` (incl. 5 reflection probes,
     3 probe groups), `Architecture`, `Decoration`, `PaperTargetGroup`, `NavMesh`, `_NavMesh`, `Ground`,
     `perf test sphere`, and `Functional Items/GrinderTerminal Return to hub`. Kept: `CoreSystems` (player, managers),
     `_SceneSettings`, `[AreaController]`, `_SoundZones`, `Functional Items/VendoMK1`. Unknown roots with renderers or
     colliders are reported (selftest check "Indoor Range stripped").
  2. `SceneSettings.SceneDef` = our def (game mode stays Sandbox); SoundZoneController default tail
     `OutsideForest`, reverb `Forest`, ambiance `None` (H3VR loop) or `Forest1`; a `PauseMenuSceneOptions` with
     "Return To Hub" (the Indoor Range has none; the game's Sniper Range, Duney, and Proving Grounds use exactly this);
     head camera far clip 3000 m.
  3. colliders (layer 3 "Environment", as the Indoor Range's walls) with H3VR2 `SurfaceMaterial` (`Def` setter links
     the colliders for ballistics), then the player is teleported to H3VR's `[ResetPoint]` (raycast to the ground) and
     `SetResetPoint` is set.
  4. textures (`LoadRawTextureData`, mips kept), Footlong Standard materials, meshes (one per H3VR renderer, world
     space), renderers (layer 3, no shadows, blend probes), LOD groups rebuilt with H3VR's thresholds.
  5. environment, steel targets, Vendo, ambience, nav mesh; fade in.
- On failure the player is sent back to the Hub (never left in a black void).

### Lighting and environment (src/Environment.cs)
H3VR2 facts: URP Forward+, main light per pixel, **no main-light shadows**, additional lights per pixel, HDR, MSAA
(captured `port\unity_test_kit\Assets\PortTest\Editor\render_settings.json`); `FogManager` rewrites RenderSettings fog
every camera from registered `FogVolume`s (none = no fog), so fog is a `Footlong.Volume` box + `FogVolume`
(as the Sniper Range does). Day: H3VR's directional light (HDR color 1.8/1.77/1.68, linear intensity, as in H3VR),
trilight ambient projected to spherical harmonics, exp2 fog 0.0003, sky converted from H3VR's 6-sided skybox to a
cubemap (H3VR2 has Skybox/Cubemap only) with H3VR's rotation 243.9 degrees, H3VR's baked reflection cubemap
(EnvCapture1, BC6H) as the default reflection. Night: H3VR's star cubemap (BC6H 4096, exposure 0.6), its skybox-ambient
SH (tiny: ~0.004, "darkest night"), no fog, H3VR's one spot light (range 5.5 m, 95 degrees) by the bench, H3VR's
generated sky reflection. The borrowed scene's light probes (Indoor Range lighting) are overwritten with the level's SH
so guns, hands, Sosigs, and the Vendo match; RenderSettings and the probe data are snapshotted and restored on
`FLSceneManager.BeforeSceneExit` and on the builder's destruction.
Sky shader: Skybox/Cubemap is not loaded while the Indoor Range is up; it is loaded from the 20 KB content bundle
`footlong.base_dedup_5ff319d1` (the game's BlackSky material + the shader) through the content system's own
`LoadBundle` + reference count, released on exit (src/GameShaders.cs).

### Materials (tools/f45x/materials.py, src/Materials.cs)
All 59 H3VR materials map onto "Shader Graphs/Footlong Standard" with keyword sets that **exist in H3VR2's content**
(scan of all 1,056 Footlong Standard materials, `notes\analysis\h2_fs_keywords.py`), so no missing variants:
`PBR`/`PBR_N` (`_BASEALPHAMODE_PBRMAP` [+`_NORMALMAP`]) for opaque, `CUT_PBR_N` (`_ALPHATEST_ON _BASEALPHAMODE_PBRMAP
_NORMALMAP`, as the game's SosigGibs billboard) for leaves and grass (two-sided via `_Cull` 0), `CUT_ROUGH`
otherwise. Render-state floats copied from H3VR2 materials (Modern1911, SosigGibs_Infected Billboard). `_PbrMap` is
O/R/M (H3VR2 names them `*_ORM`); H3VR's packed maps are re-packed at extraction: Alloy `_SpecTex` (R metal, G AO,
A roughness) and NatureManufacture (R metal, G AO, A smoothness -> 1 - A). H3VR's DXT5 normal maps (y in RGB, x in A)
have the same layout as H3VR2's own (checked on Modern1911_N), so they are used unchanged. Result: 25 CUT_PBR_N,
19 PBR_N, 15 PBR, 0 fallbacks.
Ground: Alloy Vertex Blend (4 splats mixed by vertex color) has no H3VR2 counterpart: the extractor bakes the blend per
ground piece in world X/Z (4096 for the 47 x 53 m range ground, 2048 for the six 110 m inner-ring pieces), weights
rasterized from the vertex colors, splats sampled through an affine fit of each piece's UVs (residual under 0.11 tile),
and gives the mesh planar UVs. Weighted Blend (distant ring) uses its decal texture tinted to the blend's mean color.

### Geometry decisions
- Meshes are extracted **per renderer**, cut from H3VR's static batches (already world space) by their submesh vertex
  ranges, so every renderer keeps its own bounds for culling and can sit in its LOD group. Day and night share every
  renderer and mesh (deduplicated by content hash; night's own static batches produce identical bytes).
- LOD: all levels are stored (1.49 M triangles at LOD0, 2.49 M in all LODs, 151 groups) and the LOD groups are rebuilt
  with H3VR's thresholds (config: `Lod0` for always-detailed, `LodDistanceScale`). LOD0 alone is fine for a PC; keeping
  H3VR's groups saves ~40 % of the distant tree triangles at the cost of 1 M stored triangles.
- Mesh blob: positions float32, normals/tangents snorm8, uv0 float32, 16/32-bit indices; 118 MB for 3.7 M vertices.
- Textures: DXT1/DXT5/BC7 kept bit-exact with their mips; 26 crunched textures unpacked (original crunch:
  `texture2ddecoder.unpack_crunch`; the Unity-2017.3+ variant corrupted memory on these and crashed the extractor) and
  given box-filtered mips (etcpak). Skies and reflections are cubemaps (`.f45c`, face-major, Unity's face order).
- Kiosk: H3VR's `ItemSpawnerPanelV2` at (-1.39, 0.83, -1.10) faces +X toward the bench. The Indoor Range's own
  `VendoMK1` (a scene instance, its fields only cache local positions) is moved there, facing +X (its screen and tray
  are its local +Z), on the ground (raycast).
- Targets: in H3VR's scene the `SteelTargets` stands and the clay thrower are **switched off**; the active targets are
  the hanging plates on `WoodTargetSupportAssemblage1`. These are rebuilt with their Rigidbodies (30 bodies: plates and
  chain links) and 40 CharacterJoints from H3VR's data; joints to H3VR's kinematic frame slats become world anchors.
  H3VR2's ballistics push non-kinematic rigidbodies (`ProjectileCbImpact.ApplyHitForce`), and the plates' surface is
  `ArmorSteel500_9_5mm` (H3VR: PMat_Steel/Armor_Thin), so they ring and swing.
- Surfaces: H3VR PMat (Def/MatDef read from raw bytes) -> SurfaceMaterialDef: Steel/Armor_Thin -> ArmorSteel500_9_5mm,
  Granite/Solid_Concrete -> Concrete_Solid, Wood thin/melee -> WoodSpruce_48mm, thick -> WoodSpruce_96mm,
  Dirt/Ground_* -> Sand_Solid (H3VR2 has no dirt or grass), Air -> Air. 54 (day) colliders have no PMat; their surface
  is guessed from the object name (trees -> WoodSpruce_Solid, ground -> Sand_Solid, chains -> MildSteel_10mm).
- Nav mesh: `NavMeshSurface` (agent type copied from the Indoor Range's) over 260 x 80 x 300 m around the range from
  layer-3 physics colliders, built synchronously behind the black screen.
- Ambience: H3VR's `Level_45Range_Day` loop (FSB5/Vorbis) decoded with the FMOD DLL in RETUBED's Python via ctypes
  (fmod_toolkit's own wrapper needs pyfmodex, not shipped); played by a 2D Unity AudioSource (an AudioListener is added
  to the head camera: the game itself uses FMOD's listener). H3VR's night scene uses the same day loop.

## Verified offline (how)
- Facts above about the game: read in `port\src` and in the converted content with UnityPy (`notes\analysis\h2_*.py`).
- H3VR build recognition: sizes + SHA-1 of the two levels, their shared assets, sharedassets0/9, globalgamemanagers,
  and the Steam build id (25002541); scenes found by path in BuildSettings, not by level number.
- Sky conversion: top/bottom faces oriented by edge continuity (errors 2.3 and 3.2 of 255; side seams 1.5); a brute-force
  search of the sky rotation that best matches H3VR's own reflection capture lands on 243 degrees (H3VR: 243.9),
  confirming the face layout, Unity's cubemap row order, and the rotation sign (`notes\analysis\sky_check.py`).
- Extractor: 63 s on the bundled Python; two runs produce byte-identical caches (all 114 files' SHA-256); built-in
  `--verify-only` re-reads every file (headers, chain sizes, hashes, index ranges, bounds, references): 0 problems.
- `test\run_cache_test.py`: the plugin's own `CacheModel.cs`/`CacheFormat.cs` over the cache on .NET: 18 checks pass
  (JSON model, 105 textures, 4 cubemaps, 1,010 meshes decode with indices in range and unit normals, per-variant
  triangle counts equal the extractor's, references, 40 joints, LOD groups).
- Plugin: compiles with 0 errors and 0 warnings against dev029's Managed + BepInEx 5.4.23.6 (`tools\build.py`).
- Previews in `cache\previews`: `top_range_day.png` (software top-down render, 120 m), `top_wide_day.png` (2.6 km),
  `colliders_range_day.png` / `_night.png` (collider layout, spawn, kiosk, plates, night light), `textures.jpg`,
  `sky_day_faces.jpg`, `sky_night_faces.jpg`, `bake_*.jpg` (baked ground).

## Unverified (guesses to check first)
1. Footlong Standard appearance with these values (ORM conversion, roughness defaults, `_OccRoughMetal` as a
   multiplier, two-sided leaves via `_Cull`). Brightness overall (H3VR's sun 1.8 HDR + trilight SH vs H3VR2's tonemapping).
2. `Shader.Find`/loaded-object lookup for Footlong Standard (should be loaded by the Indoor Range's own materials) and
   the Skybox/Cubemap bundle path.
3. `Texture2D(w, h, TextureFormat, mips, linear)` + `LoadRawTextureData` for DXT/BC on RETUBED's Vulkan player;
   `Cubemap(size, GraphicsFormat, MipChain, mips)` + `SetPixelData` for BC6H and DXT1-sRGB faces.
4. The SH scale of `SphericalHarmonicsL2.AddDirectionalLight` (4/N per sample assumes Unity's SH holds irradiance/pi);
   the autotest logs the ambient up/down values.
5. Overwriting `LightmapSettings.lightProbes.bakedProbes` on the Indoor Range's probes at runtime.
6. Pause-menu button 0 via an added `PauseMenuSceneOptions` (its Start sets the button; the autotest presses it).
7. Steel plates: joint stability with H3VR's limits under H3VR2's physics settings.
8. Nav mesh build time over 260 x 300 m (logged).
9. Unity audio output (AudioListener added) alongside FMOD.

## Revision 1.1 (after the first real runs: 35 of 36 checks, both variants)

| Report | Cause found | Change |
| --- | --- | --- |
| Steel plates black | Metal (Alloy packed map: metal 1, roughness 0.47) shows only reflections, and the default reflection set at runtime (`RenderSettings.customReflectionTexture`) was not used by URP | A `ReflectionProbe` (Custom, H3VR's capture, 20 km box) over the level; `ReflectionProbeLookup.UpdateProbes()` |
| Night all black | H3VR's light hung over its kiosk at (-2.19, 2.16, -1.11), aimed +X and down: inside/behind the deeper Vendo, so nothing in front was lit. H3VR's stored night ambient (SH about 0.004) is black without H3VR's color grading | Spot/point lights within the Vendo's footprint move to 0.25 m in front of its face (height, aim, range kept); NightAmbientIntensity default 3 |
| Slab at x +4..+8, z +2..+7 | H3VR's `ThingLauncher` concrete pad (the clay-thrower station; its thrower and panel are off in H3VR's scene). Its Alloy material darkens it with a UV1 occlusion map Footlong Standard cannot sample | The occlusion map's mean (0.40, strength from `_Ao2Occlusion`) folds into the base color |
| Far ground dark | Only H3VR's outer ring (Alloy/Core, DXT5 grass whose alpha holds roughness) differed from the baked inner rings in material path; normals and albedo checked equal | The outer ring is baked like the inner rings (one layer, 2048, planar UVs); opaque materials with DXT5 bases get a copy with alpha forced to 1 (the cause is a strong suspicion, not proven) |
| Shadows | Footlong Standard and URP/Lit in H3VR2's content have only Forward + DepthOnly passes (no ShadowCaster), and the URP asset has main-light shadows off (stripped receivers) | Not possible; documented |
| Test 18 / 23 / memory | Ray hit the player's capsule; `Player` is moved to the top level at runtime; profiler GPU figures read 0 in this player | Ray masked to layer 3; `Player` allowed; GPU figure is the uploaded texture and cubemap size; new checks: reflection probe, night light |

H3VR props: `FVRSceneSettings` in both scenes references a `VaultFileWrapper` (`Friendly45Default` in sharedassets11,
`Friendly45DarkDefault` in sharedassets39) that H3VR spawns at load: ClayPotLarge x9, WoodStandeeSoldierRight x9,
ClayPotSmall x7, SteelRodWithPlinth x7, SodaCanSarge x6, _FoldingTable x2, LockablePlatform, ClayPigeonSmall/Large,
SteelPlateGong, SteelPlate10InchRound, ThingFlinger (clay thrower), Destructobin (trash bin), and guns (M1911Classic,
MosinM38, Sako85, DT11, MTs255Shorty, BreakActionShorty, CyberHandgun, PinnedGrenadeM219, scope, magazines). The steel
stands under `SteelTargets` are inactive. Possible H3VR2 stand-ins (content bundles, not built): Target_PopSteel*,
Target_StandingBullseye_*, Target_SpinnerPolishPlateRack*Sandbox, MetalBarrel/PlasticBarrel, PCG_Dstr_JerryCan,
LootItem_OfficeWasteBin; positions would come from the vault file's transforms at extraction.

## Revision 1.2 (after the second runs: all checks pass; plates and night still dark; one exception at quit)

**Plates.** H3VR2 has no reflection path of its own for these shaders: `ReflectionProbeLookup` only serves
`FrostedGlassRenderer`; the game sets no global reflection properties (no `Shader.SetGlobal*` for cubemaps anywhere in
`port\src`); its procedural levels use plain `ReflectionProbe`s (`HallChunk`: Custom mode, `customBakedTexture`) and
`RenderSettings.customReflectionTexture` (`GridLevelGenerator`), which is exactly what revision 1.1 did. H3VR2's own
target steel (`Metal_TrimsheetMaster_Bare_01a_Dynamic`, keywords `_BASEALPHAMODE_PBRMAP _NORMALMAP`,
`_EnvironmentReflections` 1) is base 0.47 with metal 0.69 (ORMT means 246/128/176), a lighter, less metallic steel
than H3VR's Alloy iron (base 0.26 x color 0.54, metal 1.0). With 1.1's probe in place the plates were unchanged, so
the stock path does not deliver reflections here and the cause could not be isolated without a run. Fallback, as
agreed: every Alloy material whose packed map is mostly metal (mean above 0.5), and any float metal above 0.5, gets
metal 0; H3VR's albedo and roughness are kept. Affected: `mtl_TargetMetal`, `mtl_TargetMetalOrange`,
`mtl_TargetMetalRed` (nothing else in the level is metal). For reference, H3VR's thumbnail shows the gray plates at
about 55-68/255; with metal off the expected value under the sun is about 45-60/255. Extractor 1.2.0 (cache format
unchanged, 1); the plugin requires a 1.2.0 cache.

**Night.** Measured, not eyeballed: H3VR's own night thumbnail (`thumb_night.png`) has mean 5.7/255 and 74% of its
pixels at 2/255 or below; its "readable" parts are the light's pool on a folding table, the trash bin, and guns, all
vault props absent here. Our night pictures read means 0.9-5.2/255 with the ground and trees at the same 1-2/255 as
the thumbnail's, so the ambient matches H3VR. The spot is the same kind of light H3VR2 itself uses (its only realtime
non-directional light is `MuzzleFlashManager`'s URP point light, Realtime, per pixel), and Footlong Standard's Vulkan
code contains the Forward+ cluster loop (`_FPParams0`, `urp_ZBinBuffer` in the compiled program data). No picture so
far looked at the pool: it lies 0-2.5 m in front of the Vendo on the +X side, at the edge of or outside every view.
New: a `light_pool` picture with the light on and off, and the check "night light reaches the ground" (mean with the
light must exceed 1.5x the mean without, plus 0.002). If it fails, the additional-light path is missing and the
fallback is a dim directional moon (not built). H3VR's light also had a cookie, which URP's asset here does not
support (light cookies off); the spot is otherwise H3VR's (intensity 1, range 5.53, angle 95).

**VirtualJoint exception.** Night log, after the autotest finished and `[Save] Saving everything.` at application quit,
while bundles unload: `VirtualRigidbody.OnDestroy -> Unaffix -> RemoveFromCompoundRigidbody -> SetParent ->
VirtualJoint.OnEnable -> ResetToLockedPose` reads the transform of a connected body already destroyed. The level was
unloaded about 6 s earlier (check: 0 of its objects alive), the mod creates no `VirtualRigidbody` or `VirtualJoint`
(its targets use `Rigidbody` and `CharacterJoint`), and the day run's identical quit did not log it: the order in
which Unity destroys objects at quit. To compare: `-f45-autotest indoor -f45-autotest-out <folder>` loads the stock
Indoor Range, returns to the Hub, and quits the same way; run it and `night` a few times each and grep for
`VirtualJoint`.

New autotest checks: "night light reaches the ground" (night) and "steel plates not metallic" (both).

## Revision 1.3 (third runs: day 38 of 38; night: the spot measured 0.0057 lit, 0.0054 unlit)

**Why the spot is dead, from files.** The URP asset (decoded from the game's data into
`port\unity_test_kit\Assets\PortTest\Editor\render_settings.json`) allows it: additional lights per pixel (mode 1),
4 per object, light layers off (`m_SupportsLightLayers` false, so rendering-layer masks are ignored), renderer layer
masks all -1, renderer Forward+ (mode 2), light cookies off. The light is Realtime with culling mask everything. No
setting excludes it, so there is nothing to flip at runtime. What remains is the shader: Footlong Standard's player
programs are in its compressed blob, and the variant list (which keyword sets, including `_CLUSTER_LIGHT_LOOP`, were
kept for which material keywords) could not be read without parsing that blob. The spot object stays, harmless.

**Moon.** `NightMoonIntensity` (default 0.6, 0 disables): a directional main light, color (0.55, 0.65, 0.9), 35 degrees
up from behind the firing line (which faces +Z), 15 degrees to the side; `RenderSettings.sun` is saved and restored
with the rest. Tuning from run 3's day pictures, with the GT tonemapper's toe (linear start 0.22, black tightness
1.33) inverted:
- day ground near the firing point: display 0.1375 linear (105/255), scene about 0.154; sun term
  3.55 x 0.75 plus ambient 0.77, so the ground albedo is about 0.045. The day gray plate (0.0215 display, vertical,
  sun N.L 0.39) gives albedo about 0.019, matching the texture x color estimate (0.014), which supports the model.
- target ground 8/255 needs about 0.0073 in the scene; the night ambient gives 0.0015; the moon must add about 0.0058,
  which is 0.6 x 0.386 (moon color luminance) x sin 35 x 0.045.
- expected: ground near the firing point about 8/255, wooden frames about 8-10/255 (they face the moon), red and
  orange plates about 25-35/255 in their own color, gray plates about 3-4/255. The gray plates cannot reach 10-15/255
  while the ground stays at 6-10: their albedo is 0.4 times the ground's. They read as dark shapes on the frames.
- the night ambient keeps H3VR's value at NightAmbientIntensity 3, as in 1.1.

The autotest's "night light" and "night light reaches the ground" checks report "approximated" when the moon is on,
and the lit and unlit pool readings stay in the log. New picture `firing_line` (firing point toward the targets, 60
degrees) logs its mean and the sRGB level of the ground 3 m ahead and of the plates.

## Revision 2.0 (cache format 2, extractor 2.0.0, plugin 2.0.0)

**Ground resolution.** The bake stays for the low-frequency blend; each ground piece is split by dominant H3VR layer
per triangle (vertex-color weights) and each part gets Footlong Standard's `_DetailMap` (`_USEDETAILMAP`, on UV1, `_DetailScale` 2,
as H3VR2's own HallOffice_Wallpaper uses it: a gray map tiled by its own ST). The detail map is the layer's luminance
divided by its blur at the bake's texel size, stored around 0.5 linear (sRGB texture), so the bake's own content is
not doubled. UV1 holds the layer's own uv x tiling (mesh flag 8, a new section after UV0). Texels per meter near the
firing point (Ground_Center, 47 x 53 m): before 82 (bake 4096); after 82 for color plus H3VR's layers at 911
(MountainTerrain), 994 (SoilAndGravel), 1243 (LargeScaleGrass), and 1367 (WoodChipGroundCover). Inner rings 17 ->
186-455; outer rings 11-15 -> 82 (H3VR's own outer-ring density). Not possible: ground normal maps (Footlong Standard's
normal map follows the base UV; the detail slot has no normal). Other surfaces: every texture is at H3VR's full size
(crunch unpacked at full resolution, mips rebuilt), RETUBED's quality has mip limit 0; anisotropic filtering raised
from 4 to 8. Unverified: the detail map's exact blend in the shader (multiply by map x scale is inferred from H3VR2's
wallpaper: map 196/255 sRGB x 1.8 = about 1).

**Steel stands.** `SteelTargets` (H3VR ships its eleven stand roots switched off) is walked as if on: two large
diamonds, two small diamonds plus three more, two tombstones A, two tombstones B, on kinematic hangers with H3VR's
character joints. None overlap other objects; the two small diamonds at (-3.9, 5.1) and (-4.4, 5.0) stand 0.44 m apart,
as in H3VR.

**Vault props** (`tools\f45x\props.py`, `vault.py`). The VaultFileWrapper bytes (sharedassets11:332 day,
sharedassets39:5 night) give each element's ObjectID, type, position, forward, and up. Props come from the player's
`StreamingAssets\assets_resources_objectids_toytargetstools` bundle; a body per prop, renderers and colliders in its
space; first-level shards of H3VR's UberShatterable as inactive bodies. Behavior: clay pots and pigeons shatter (the
plugin's `F45HitRelay` implements the game's `IGetHit` on each collider; `ProjectileCbHitSend` calls it); cans, gong,
and 10-inch plate are dynamic; standees are kinematic and fall when hit; rods, tables, bin, and clay thrower are
static. Day and night: 46 props each (9 large pots, 7 small pots, 9 standees, 7 rods, 6 cans, 2 tables, bin, thrower,
gong, 10-inch plate, 2 clay pigeons), 112 shard bodies in all. Not rebuilt: LockablePlatform (not in that bundle),
the soda cans' crumple and burst states, the bin's and thrower's functions.

**Vault items** (H3VR2 stand-ins, spawned by `Items.SpawnItemAsync` as the Vendo's Spawnr does, 3 cm above the
vault position; names are tried in order against ItemDef names and reference tails):

| H3VR item (count, where) | H3VR2 item | Match | Why |
| --- | --- | --- | --- |
| M1911Classic (table behind the spawn) | M1911A1 | exact | same pistol, .45 ACP |
| MagazineM1911 | M1911A1_7rd_Magazine | exact | its 7-round magazine |
| MosinM38 (platform at 2.2, -0.8) | Mosin9130 | closest | same 7.62x54mmR family; no M38 carbine |
| 762x54mmRStripperClip x2 | StripperClip_Mosin | exact | Mosin stripper clip |
| Sako85 | M24A2 (then M24A1) | closest | bolt action with a box magazine |
| MagazineSako85 | Magazine_M24A2 | closest | the M24A2's magazine |
| Scope3-12x | Scope_VRZ_6_36x56mm | closest | variable scope covering 6-12x |
| DT11 (far table at 8.1, 3.5) | CoachGun12g | closest | two-barrel 12-gauge break action |
| BreakActionShorty | ThrowbackSingleShotgun_12Gauge | closest | short 12-gauge break action |
| MTs255Shorty | Model37_Stakeout | closest | short 12-gauge; no revolver shotgun |
| CyberHandgun (downrange, 8.6, 33.8) | Modern1911 | closest | fictional handgun -> modern pistol |
| MagazineCyberHandgun | M1911_8rd_Magazine | closest | the Modern 1911's magazine |
| PinnedGrenadeM219 | Grenade_M67 | closest | pin-pulled frag grenade |
| 12GaugeShell00Buckshot | Round_12GA_2_75_00Buck | exact | |
| 12GaugeShellNo4Buckshot x2 | Round_12GA_1_75_No4Buck | exact | |
| 12GaugeShellSlug | Round_12GA_2_75_LeadRoundSlug | exact | |
| 12GaugeShellTripleHit | Round_12GA_2_75_00BuckMagnum | closest | novelty multi-projectile |
| 12GaugeShellDragonsBreath | Round_12GA_3_5_00BuckMagnum | closest | incendiary novelty, no counterpart |
| 12GaugeShellFreedomfetti | Round_12GA_2_75_00BuckFrangible | closest | confetti novelty |
| 12GaugeShellSWAG12FA | Round_12GA_1_75_LeadRoundSlug | closest | solid-projectile novelty |
| M3Carbine (night) | M4A1 | closest | no M1/M2/M3 carbine |
| MagazineM2Carbine (night) | Magazine_USGI_30rd | closest | the M4A1's magazine |
| Mk12Mod1 (night) | M4A1 | closest | same AR-15 platform, 5.56 |
| MagazineStanagUSGI30rnd (night) | Magazine_USGI_30rd | exact | |
| T12Scope (night) | Scope_VRZ_1_6x24mm | closest | thermal scope -> low-power variable |
| LockablePlatform | none | | tool with no counterpart |
| PVS31 (night) | none | | night vision, no counterpart |

The names are H3VR2 content asset names (bundles `footlong.base_<name>` exist for each); that they are the ItemDef
names is unverified until a run (the log lists similar ItemDef names for any miss).

## Revision 2.1 (cache format 3, extractor 2.1.0, plugin 2.1.0)

- **Ground.** Run 2.0's `ground_close` picture shows 1-2 cm blobs at 2 m (about 2.3 mm per pixel there): the bake's
  1.2 cm texels, bilinear, with no finer detail, so the detail map never reached the screen. Cause: in H3VR2's content
  `_USEDETAILMAP` appears only together with `_USECUSTOMLIGHTMAP _ENVIRONMENTREFLECTIONS_OFF _SPECULARHIGHLIGHTS_OFF
  _BASEALPHAMODE_ALPHAROUGH` (HallOffice/HallService materials); shipped variants are only those combinations, so our
  `_BASEALPHAMODE_PBRMAP _USEDETAILMAP` material fell back to a variant without detail. Now (default) each dominant-layer
  part uses H3VR's layer texture itself as the base map (full 2048 DXT5, alpha forced opaque) on the layer's tiled uv,
  with H3VR's layer normal map (Ground_Center's four `_Normal0-3`; tangents computed by Unity), in the stock
  `_BASEALPHAMODE_PBRMAP _NORMALMAP` variant. Vertex colors (RGBA8, flag 32) carry H3VR's blend relative to the layer's
  own mean color (clamped to 1), applied with `_VertexColorStrength` 1 (a property, no keyword; its exact formula is
  unverified). Texels per meter near the firing point: 911-1367 (was 82 in the pictures).
- **Clay thrower.** Its Alloy material has `_EMISSION` with color (12, 7.8, 1.5) and an `_EmissionMap`; the map was not
  carried, so the whole body glowed white. The emission map is now set.
- **Concrete pad (not fixed).** Its mesh (ThingLauncher, static-batched, 47 triangles) has consistent winding and
  normals (top faces +Y), the ground is 0.3 m below its top, and no other renderer covers it; the top renders (31, 42,
  37) and the lit side 155-180. Next step: a close picture of the pad from above.
- **Vendo.** After the tables are built, the Vendo slides along its side axis until H3VR's folding table is 0.45 m clear
  (facing kept); the self-test reports the shift and that no Vendo collider overlaps a table.
- **Items on tables.** An item within 0.25 m of a table's footprint and top is placed inside the top (0.1 m from the
  edges), 6 cm above it. CyberHandgun and its magazine (8.6, -5.3, 33.8) lie on H3VR's Ground_InnerRing1 (surface
  -5.338 there).

## Revision 2.2 (extractor 2.2.0, plugin 2.2.0, cache format 3)

- **Ground blending.** Shipped Footlong Standard variants with transparency or alpha test (from H3VR2's 1,056
  materials): `_ALPHAPREMULTIPLY_ON _BASEALPHAMODE_PBRMAP _NORMALMAP _SURFACE_TYPE_TRANSPARENT` (20), `_BASEALPHAMODE_PBRMAP
  _NORMALMAP _SURFACE_TYPE_TRANSPARENT` (1), `_ALPHATEST_ON _BASEALPHAMODE_PBRMAP _NORMALMAP` (2, our foliage path), and
  ALPHAROUGH/ALPHATINT ones. None takes a second, non-tiling mask, and no H3VR2 material uses vertex color, so the
  blend is geometric plus a texture-alpha dither: the ground is subdivided (0.35 m triangles on Ground_Center, 2 m on
  the inner rings), drawn once opaque with H3VR's layer 0, then layers 3, 2, 1 as alpha-tested overlays (queue 2450 +
  layer, lifted 1.5 mm per layer) on the triangles where they have weight. Each overlay texture is H3VR's layer at full
  resolution with a tiling, rank-equalized value noise (about 16 texels per cell) in its alpha; `_BaseColor.a = 0.5 /
  (1 - c)` lets a fraction c pass the 0.5 cutoff, with c from H3VR's weights top-down (c3 = w3, c2 = w2 / (1 - w3), ...)
  in 8 steps. Vertex tint dropped (it did not act). Ground_Center: 388,000 triangles. Unverified: that the alpha test
  uses base alpha x `_BaseColor.a`.
- **Vendo.** Placed out of the forward view: candidates step back from the kiosk spot along the kiosk's facing, then
  sideways; the first spot clear of every prop by 0.45 m, more than 60 degrees from downrange, within 3.5 m of the
  spawn, on the ground, wins; it faces the spawn. Check "Vendo beside the spawn" tests exactly that.
- **Items on tables.** After spawning, an item that H3VR had on a table lies on its thinnest axis, long axis along
  H3VR's yaw, resting on the top and moved inside its edges (4 cm).
- **Pad.** New picture `pad_top` from above (6.4, 2.6, 2.2) toward the pad.

## Revision 2.3 (extractor 2.3.0, plugin 2.3.0, cache format 3)

- **Vendo in the air.** The ground ray (from 3 m up, layer 3) hit the Vendo's own top collider, so it was "dropped"
  onto itself at y 2.00. The ground now comes from `RaycastAll` filtered to the level's own collider objects (the
  Vendo and props ignored), for the first placement, the clear-spot search, and the self-test. The search tries the
  kiosk spot stepping back, then a ring around the spawn (70-180 degrees from downrange, 1.8-6.5 m), with the
  distance limit relaxed 3.5 -> 5 -> 7 m; every rejected candidate is logged with its reason.
- **Items spawned twice.** `VaultItems.Spawn` ran at both `PlacePlayer` calls (44 day items were 22 x 2, the first
  batch before the tables existed); it now runs once, after the props.
- **Hangs.** No unbounded or scaled-time waits found in the build or the self-test (all waits are realtime with
  limits); the likely cause is the player not rendering frames while unfocused. The self-test now sets
  `Application.runInBackground = true`, marks stages with realtime limits (60 s; Hub boot 600 s; pictures 120 s;
  Indoor Range load 90 s), fails a "watchdog" check, writes the summary, and quits with exit code 3 when one runs
  over; a background thread ends the process with exit code 4 if no frame comes for 120 s.
- **Pad top.** Cheap check only: its material (Alloy/Core `phong1`) has no packed map, metal 0, roughness 1. Roughness from
  floats is now capped at 0.95 (harmless); otherwise left, as agreed.

## Revision 2.4 (extractor 2.4.0, plugin 2.4.0, cache format 3)

- **Vault flags.** Each vault element stores H3VR's FVRPhysicalObject flags (IsKinematicLocked, IsPickupLocked, plus
  weapon states); `vault.py` now reads them and `props.py` uses them instead of guesses. Day vault: kinematic-locked
  = SteelPlateGong, SteelRodWithPlinth x7, _FoldingTable x2, Destructobin, WoodStandeeSoldierRight x9 (pickup allowed
  on the standees but kinematic), LockablePlatform; loose physics = ClayPotLarge x9, ClayPotSmall x7, SodaCanSarge x6,
  ClayPigeonSmall/Large, SteelPlate10InchRound, ThingFlinger. The far gong (3.6, 16.7, 166) is now static; standees no
  longer fall when hit (H3VR's are locked). `pickup` is recorded per prop for the grab work still to do.
- **Extra stands.** The eleven `SteelTargets` stands H3VR ships switched off are dropped at load unless
  `Gameplay.ExtraSteelStands` (default false) is on.

## Revision 2.5 (extractor 2.5.0, plugin 2.5.0, cache format 4)

H3VR's scripts are read with ILSpy's engine (`_analysis/tools/ilx`, already in the project) from the player's
`h3vr_Data\Managed\Assembly-CSharp.dll` into `notes\analysis\h3vr_src\` (dev only): UberShatterable, SodaCan,
Destructobin, VaultElement/VaultSystem, Damage, BallisticProjectile, Explosion, FVRPhysicalObject, SteelPopTarget,
AudioEvent, FireArmRoundClass. Script fields without type trees are read by `tools\f45x\h1script.py` in H3VR's field
order; every reader checks it consumed the object's bytes exactly (all pots, pigeons, standee parts, can: exact).

**2a/2b lighting (cause found).** Mesh normals and spaces are right everywhere (all 1,029 meshes: face winding agrees
with vertex normals except double-sided foliage cards; the pad is not static-batched and is in world space). The common
factor of every wrongly lit surface is the material path: the pad (`phong1`) and the inner/outer ground rings use
Footlong Standard's keyword set without `_NORMALMAP` (in H3VR2's content only 19 debug materials use it), or the
normal-map set with no map assigned (the rings' blend overlays: shader default "bump"); every surface with a real normal
map (center ground, trees, steel) renders right. Fix (plugin, `Materials.WithNormalMap`): PBR -> PBR_N, PBR_EMIT ->
PBR_N_EMIT, and a flat 4x4 normal map in H3VR2's own layout (y in RGB, x in alpha, 128 = 0, linear; checked on
Modern1911_N: R=G=B=y, A=x) on every _N material without a map. Config `Debug.FlatNormalMaps` (default on) turns it off
for comparison. Light probes: all scene probes hold the level's SH, so probe anchors cannot differ; the self-test logs
interpolated probes at four places. Self-test: pictures `boundary_east`, `boundary_south` (readings 3.5 m inside and
outside the center piece; pass within 30 %), `pad_south`, `pad_north` (top must read above 60/255).

**Breakables (items 4, 5, standees).** Extracted per UberShatterable (cache `breakables.shatter`): node, Core, C,
integrity, DamageMults_PMEC, DamagePreMultCutoffs_PMEC, force flags, shard bodies (all levels, built switched off),
pass-through targets, SpawnOnShatter effects with their points (body-relative poses), and AudEvent_Shatter (clips as
WAV in `sfx\`, volume and pitch ranges). Values (H3VR):
- clay pots (large and small share them): integrity 1000; mults P 5, M 10, E 10, C 40; cut-offs C 20. Projectile
  breaks at blunt+piercing >= 200 (one hit or summed), explosive >= 100, collision (min(speed,10) x other mass (5 for
  static) - 20) x 40 >= 1000, i.e. 9 m/s on the ground (about 5.7 m of fall with the pot's drag 0.45); damage
  accumulates. 3 large shards (C cut-off 0: break again at 5 m/s on the ground), each with 3 small shards (C cut-off
  500: never by collision). Effects: SmallParticles_Lots + DustMinor (clay-colored "smokey" dust, tint 1/0.62/0.42);
  sound Claypot_Shatter_1-4, volume 0.28-0.30, pitch Random.Range(0.8, 0.5); shards: Shatter 0.1-0.2, pulverize 0.10-0.14.
- clay pigeons: P x1000 (any bullet), C 40 cut-off 20; shards C x120. Sound ClayFlowerPot_ShatterComplex 0.4, pitch 1-1.1.
- standee parts (7: Bottom, Chest, Head, LeftLower, LeftShoulder, RightLower, RightShoulder): no rigidbody, Core = the
  part's mesh, mults P 5, M 2, E 5, C 20, cut-off C 5; on break the mesh goes, 2-6 pieces fall loose (ApplyForce and
  directional force), DustMinor + meshparticles (wood chips), sound ww_woodclatter_1-4 0.30-0.34, pitch 1-1.2. Pieces:
  P 5 (break again into chips at 200), never by collision. The standee body stays kinematic.
- soda can (SodaCan): kinetic > 400 explodes (SodaExplosion_Omni: yellow mist, ExplodingCan sound, can destroyed;
  MaxSodaForce 4); kinetic > Random(200, 400) ruptures (directional burst, ruptured mesh by hit side); projectile >= 0.5
  crumples it and starts a spray (SodaSprayer + SodaSpray sound; pressure falls 0.1/s per spray, mass 0.4 -> 0.05).
  Every hit pushes it by strikeDir x kinetic x 0.01 (impulse).
- Mapping H3VR2 -> H3VR damage: H3VR's Dam_TotalKinetic is the energy the bullet lost in the object; H3VR2's hit events
  carry mass and velocity before and after (ProjectileEvent.KineticEnergy - KineticEnergyAfter), summed over the hits;
  blunt and piercing get half each (H3VR splits 10/90 to 90/10 by bullet type).
- Effects: H3VR's particle prefabs rebuilt with Unity's ParticleSystem from the extracted modules (fx in the cache);
  mesh chips use the level's Footlong Standard materials, dust billboards a particle shader found at runtime.

**Items 1 (magazines).** Vault elements carry LoadedRoundsInChambers and LoadedRoundsInMag (FireArmRoundClass ints):
day: both 7.62x54R clips 5 x FMJ, Sako 85 magazine 5 x FMJ, M1911 magazine 7 x FMJ, CyberHandgun magazine 10 x
DSM_Slugger (33); night: clips 5 x FMJ, M2 Carbine magazine 30 x FMJ, STANAG 30 x FMJ. No gun is stored loaded or
chambered (all chamber lists and gun magazine lists empty; no element is attached to another). H3VR2 loads containers
with `RoundContainerUtil.TryLoadRoundContainer(go, roundItemDef, count)` (Magazine/StripperClip.LoadWithRound caps at
capacity; ItemConfigSpawner does the same after Items.SpawnItem). Round choice: among the container's compatible rounds
(ItemRoundContainerDef.CompatibleRoundTypes vs ItemRoundDef.ParentType), the name fragment for H3VR's class (FMJ:
"_FMJ_", preferring the container's DefaultRound when it matches; DSM_Slugger: "PlusP" then "_JHP"), else DefaultRound.

**Pickup rule (item 8).** H3VR: FVRPhysicalObject.IsInteractable/IsDistantGrabbable are false only when IsPickUpLocked
(or pivot-locked); a kinematic-locked object can be grabbed (BeginInteraction makes its rigidbody dynamic while held;
EndInteraction makes it kinematic again where it is let go). So standees (pickup allowed, kinematic-locked) are
grabbable and freeze where released; gong, rods, tables, and bin are pickup-locked. DistantGrabbable is a per-prefab
field (default true) that is not read (FVRPhysicalObject's layout is long); taken as true.

**Bin (item 9).** H3VR's Destructobin (on the DestructionTrigger box): OnTriggerStay -> any collider whose
attachedRigidbody has an FVRPhysicalObject, not the bin itself (p is null in the prefab), not in a quickbelt slot, not
harnessed, with no parent transform, not a Sosig link: released from the hand if held, then Object.Destroy. No sound or
effect.

**H3VR2 side (from `port\src`).**
- Grabbing (src/Grab.cs): H3VR2's runtime recipe (MultiGrabInstance, MeatmasTree): Rigidbody with gravity set, colliders,
  then `Throwable` (requires and adds `Interactable`; implements `IDistantGrabbable`). Hands find candidates by
  `OverlapSphere` on their `HoverMask` via `collider.attachedRigidbody` -> `Interactable` (no registry); distance grab
  ray-casts `HoverMask | blocking`, then `Throwable.CanDistantGrab` (false for kinematic bodies unless
  `canDistantGrabWhileKinematic`). No GrabPoint: the "free grab" keeps the hand's relative pose (GrabPoint needs a
  HandPoseAsset). Props keep their colliders on Default (0) and get a trigger box on layer 7 (InteractionTrigger,
  collides with nothing; MeatmasTree's grabbable proxies use it) in case the hover mask lacks Default; the self-test logs
  the mask. H3VR2 never toggles isKinematic on grab, so the standees' H3VR kinematic lock is done with
  `Interactable.OnFirstGrab/OnLastDrop`. Breaking releases the hand (`Interactable.ForceDrop`) and stops grabbing.
  Not set: Throwable's impact sounds (`_audioProfile`, H3VR used AudioImpactController); empty means silent impacts.
- Bin (src/Bin.cs): no despawn API exists in H3VR2; ItemDestroyerGate and the Vendo's RecyclR `Object.Destroy` the item
  root (`SerializableObjectRoot`), every body of a `CompoundRigidbody`. The bin does the same, skips stored/worn items
  (`Storable.IsInStorage`, H3VR's quickbelt rule) and Sosig links, drops held items first (`ForceDrop`, no throw), and
  destroys this level's grabbable props (pots, cans, ...). Shards are not physical objects in H3VR and stay.
- Hits: `ProjectileCbHitSend` calls `IGetHit` only on the hit collider's own GameObject, so a relay sits on every
  collider. FragExplosion fires real fragments (100 random, plus up to 3 aimed per hittable within 10 m); a Harmony
  prefix on `FragExplosion.Explode` notes explosions so fragment hits within 12 m and 0.5 s count as H3VR's Explosive
  class (H3VR2's hits carry no class). H3VR's Explosion also damaged each collider separately; here each fragment hit is
  separate.
- Particles: H3VR2 uses ParticleSystem prefabs widely; the billboard shader is the pipeline's
  `defaultParticleMaterial.shader` (URP Particles/Unlit), else a named URP particle shader; mesh chips use the level's
  Footlong Standard materials. Sounds: everything in H3VR2 is FMOD; H3VR's clips play through Unity AudioSources (3D,
  logarithmic 1-500 m; the soda effects keep their AudioSource settings), with H3VR's speed-of-sound delay.

**Self-test additions (Autotest.cs).** Stage "lighting checks": light probes at four places; pictures
boundary_east/south with center/surround readings (check within 30 %); pad_south/north with top and side readings
(check top above 60/255). Stage "behavior checks": magazines and clips (round count vs min(stored, capacity)); a .45
ball round (477 J) through `IGetHit.OnHit` on a large pot (shattered, body gone, shards active, effects, sound); a 5.56
round (1,767 J) on a can (exploded, mist particles alive, sound) and a .22 (142 J) on another (logged); a .45 on a
standee's head (mesh off, pieces loose, standee kinematic and still); pots dropped from 10 m and 0.4 m (one breaks);
gong still over 4 s; grab components plus the hands' own overlap and distance-grab ray on every grabbable prop; the
10-inch plate grabbable and locked props not; standees kinematic with distance grab allowed; a gun and a can pushed
into the bin volume deleted; an M67 spawned with `Items.SpawnItemAsync` and its `HandGrenade.Explode` (private, by
reflection) next to a pot and a can moved 30 m off the range (pot shattered, can gone).

**Open after 2.5 (needs a game run).** Whether URP's particle shader variant for transparent billboards exists in the
player; the hover mask; the frag fragments' deposited energy at range (H3VR's explosion damage curve is per prefab and
not read); `Wav.ToClip` for the 16 effect clips; whether the flat-normal fix matches H3VR's brightness at the boundary
(self-test readings).

## Revision 2.6 (extractor 2.6.0, plugin 2.6.0, cache format 5)

**2.5's run.** The day log's "ArgumentException: The entity does not exist" came from the self-test only: its hand-built
bullet was handed to every IGetHit on the collider, including the game's own `SurfaceMaterial`, which reads the
projectile's ECS entity (a real hit has one). It ended the behavior coroutine after the magazine check, so the
breakable, drop, gong, grab, bin, and grenade checks of 2.5 did **not** run (38 of 38 in the level stage). The mod's
relay reads only the hit events' own fields, so players cannot hit this. Now the self-test calls only the mod's relay,
and every test group runs inside `Guard`, which turns an exception into a failed check and lets the others run.

**Steel hit sounds (H3VR's ReactiveSteelTarget).** Read per object (`h1script.reactive_steel`): the gong rings
MetalTargetHit2 (volume 0.40-0.45, pitch 0.85-1.2); the 10-inch plate, hanging plates, tombstones and diamonds
MetalTargetHit1 (0.35-0.40, 0.7-1.2); rods and stand hangers MetalTargetHit1 (0.10-0.15 / 0.30-0.40, pitch 1.2-1.5);
all refire 0.1 s, pool GenericLongRange. Rule: projectile damage only; volume range x clamp(kinetic x 0.0025, 0.05, 1);
delay distance to the head / 343 + 0.04 s (scene setting DampenSteelTargetHitSounds, x 0.3, not read: taken as off).
H3VR's pooled sources (resources.assets `PooledSource_<type>`) are extracted (cache `breakables.pools`) and every H3VR
sound now plays with its pool's settings: GenericLongRange min 1, max 250 m, custom rolloff (1 at 1 m, 0.459 at 68 m,
0 at 250 m, H3VR's tangents), spread 80 degrees, doppler 1; Generic (pots, standees) max 150 m with H3VR's 1/distance
curve; the soda effects keep their own AudioSources (custom curves kept). The gong at 167.8 m: attenuation 0.071, heard
volume about 0.03 for a full-energy hit, delay 0.529 s. Not rebuilt: bullet-hole decals, the extra "force juice" impulse
(H3VR2's ballistics already push the plates; the gong is kinematic), the SteelPopTarget signal.

**Distance grab.** InteractionHand.DistanceGrab teleports the object to TargetItemPosition; with no GrabPoint that is
`hand.TransformPoint(grabInfo.interactablePos)`, the offset recorded at the grab, i.e. where the prop already was. A
Harmony postfix (`DistanceGrabFix`) puts the prop's collider point nearest the palm onto the palm
(`animator.GetUnanimatedPalmPosition`), rewrites `grabInfo.interactablePos` (a public field), and moves the body there;
Throwable then holds it in the hand. Direct grabs are unchanged (held where touched, the hand in its free pose, as before).
Hand poses are not needed: the free pose is the game's own for objects without grab points. Self-test: DistanceGrab on
the 10-inch plate (or another free prop), surface-to-palm under 5 cm after 1.5 s.

**Night pad check** compares the pad's top with the ground beside it (at least 70 %); day keeps the 60/255 floor.

## Revision 2.6.1 (plugin 2.6.1; extractor 2.6.0 and cache format 5 unchanged)

From 2.6's first full behavior run (day 52/5, night 55/4):
- **Pot shot, 2 of 3 shards (day).** The mod is right, the check was wrong: the pot's large shards have collision
  cut-off 0 (H3VR), so one flung onto the ground at 5 m/s or more breaks again at once (the run's 4 effects = the pot's
  2 + one shard's 2). The check counts shards released (active or themselves shattered) and logs how many broke again.
  New picture `pot_break` from 1.4 m a few frames after the hit. Particle shader: 2.6 fell through to `Sprites/Default`
  (the pipeline's default particle material was not usable and Shader.Find found no URP particle shader). URP draws
  legacy passes without a LightMode tag (SRPDefaultUnlit), and Sprites/Default is alpha-blended with vertex color x
  tint x texture, so the dust should render, but its blend is fixed (the soda spray's additive look becomes alpha).
  2.6.1 first takes the shader of a ParticleSystemRenderer the game has loaded whose shader is
  "Universal Render Pipeline/Particles/*" (e.g. the hands' distance-grab particles); the log names the choice.
- **Gong.** Every value passed; the check compared H3VR's clip name with the Unity clip's name ("F45 " prefix). Fixed.
  Loudness: H3VR's GenericLongRange pool outputs to the "Enviroment" group of its Master mixer
  (Master > SFX > Ducking > Enviroment, every fader 0 dB). Effects on the way: Enviroment compressor (threshold -3 dB,
  attack 10, release 20, make-up 0 dB) and a -12.3 dB send to the reverb return; Ducking: duck volume (sidechained from
  the player's gunfire, make-up 0); Master: compressor (threshold -1 dB, make-up 0) and a 22 kHz low-pass. No make-up
  gain anywhere, so H3VR's direct level is the AudioSource's volume x its custom curve, as built (0.03 at the spawn).
- **Grab check** counts only props still in one piece; earlier checks had broken two pots and binned a can.
- **Bin.** The objects deleted were the test's own (a shotgun shell by day, the M4A1 at night); the bin deleted nothing
  of the level by itself. The repeated lines came from OnTriggerStay arriving per collider and per physics step until
  Destroy takes effect; each object is now handled once. The check's condition was self-contradictory; fixed.
- **Can and grenade.** H3VR's SodaCan explodes above 400 kinetic whatever the damage class, and H3VR's Explosion gives
  PointsDamageMax x falloff to every collider regardless of material. H3VR2's fragments pass through a thin can and lose
  little energy, so explosive hits now count the fragments' full (incident) energy. The check reports the can's hits.
- **"Can't add component to object that is being destroyed"** appears in both logs at scene activation before the mod
  builds anything and at application quit after the level was unloaded (check: 0 of its objects alive); the mod adds
  no components at either time. Not the mod's.

## Revision 2.7 (extractor 2.7.0, plugin 2.7.0, cache format 6)

**Grenade blast as in H3VR.** H3VR's frag explosion (FistVR.Explosion on `FragGrenadeExplosionSound_Shrapnel`, the frag
explosion in the weaponry_support bundle; read with `h1script.explosion`, exact field layout, 4-float keyframes): radius
10 m, PointsDamageMax 10,000, DamageCurve over distance (0.45 m -> 1.0, 1.21 m -> 0.297, 7 m -> 0.02, clamped), x 0.5
outdoors (Explosion.Explode: 1.5/1.2/1.0 only in indoor sound environments), damage per collider in the sphere (no
per-object dedupe), 90 % blunt and 10 % piercing, class Explosive; plus 120 shrapnel BallisticProjectiles at 150-400 m/s.
The M219's link to this prefab runs through a file outside that bundle and was not traced; it is H3VR's frag explosion
(the other Explosion prefabs there are the cyber frag, a shaped charge, and shotgun specials). Built: the Harmony prefix
on H2's FragExplosion.Explode applies that radius damage to every collider with the mod's relay (`Explosions.Blast`);
H2's fragments stay projectiles (deposited energy), standing in for H3VR's shrapnel, so nothing is counted twice.
Not rebuilt: H3VR's line-of-sight test (x 0.01 behind its blocker layer; nothing in this level is on it). At 1 m a can
takes about 2,150 (bursts above 400); a pot breaks from any collider within about 7 m (x 10 against 1,000).

**Particles.** 2.6.1 used the shader of a game particle renderer but built its own material. 2.7 clones a loaded game
material on "Universal Render Pipeline/Particles/Unlit" (preferring an alpha-blended transparent one), so keywords and
blend state are a shipped variant, then sets the texture, color, and blend factors (incl. alpha blend factors). The
self-test takes `pot_break_015`, `pot_break_040`, and `can_mist_015` and logs, per particle system, count, bounds, start
size and color, renderer, material, shader, keywords, base texture, color, queue, and layer.

## Revision 2.7.1 (plugin 2.7.1; extractor and cache unchanged)

**Invisible barrier around the gong (headset report).** Cause: the borrowed Indoor Range's `_Ballistics` object carries
H3VR2's `GlobalProjectileDelete`, whose box (read from its scene bundle: center (-3.25, 0, -39.3), extents (38.3, 30.1,
83.8), i.e. x -41.5..35, y -30..30, z -123..44.5) is where bullets may live: BallisticFreezeSystem freezes any projectile
outside it and deletes it after FreezeDeleteTime (1 s), with no hit and no impact effect. Everything past z 44.5 (the
gong at z 166 and the ground around it) and above 30 m was unreachable; a shot from close by still hit, because the
first flight step is resolved before the freeze check. Colliders were ruled out: near the gong and along the line from
the firing point there are only the outer-ring ground mesh (not convex), the gong's own collider, a tree, and a standee;
no Air surfaces; the gong is pickup-locked so it has no grab volume; projectiles ignore triggers anyway
(ResolveFlightJob: QueryTriggerInteraction.Ignore, mask BallisticsEventManager.LayerMask, default -1). Fix
(src/Ballistics.cs): the level sets the box to its own extent (every static renderer of the variant, about x -3,640..
3,630, y -320..270, z -3,630..3,700 (the far scenery), plus 50 m around and 500 m up; the scene's box included), as the game's procedural levels do
(GridLevelGenerator -> GlobalProjectileDelete.SetBounds), and restores the scene's box on leaving. Self-test "bullets
reach the gong and the ground out to 200 m": the box must hold every path; from the firing point to the gong and to 100
ground points (every 10 m to 200 m, offsets -30..30 m) a ray with the game's mask and trigger rule must first hit its
target (or level terrain that hides it), solid and with a SurfaceMaterial; every blocker is logged.

## Revision 2.7.2 (plugin 2.7.2; extractor and cache unchanged)

- **Pot drop "regression" (the test).** The game log shows `[Pause] OnApplicationFocus(False)` / `Game Paused!` during the
  2.5 s real-time wait of the drop check: the window lost focus, the game paused itself (time scale 0), and both pots
  hung in the air until the wait ended; nothing touched the breaking rule (2.6.1 and 2.7 measured 7.2 m/s -> 643 per
  impact). The check now waits 4 s of game time (up to 60 s real), logs the 10 m pot's height and speed every 0.25 s,
  and says if the game was paused.
- **Bullet paths.** The 4 "blockers" of 2.7.1 were visible objects (the Vendo, the clay thrower, a steel plate, a
  standee). The check now fails only on a trigger, something invisible (no enabled renderer on the collider, its
  parents, or its body), or a path leaving the bullet box; it reports the gong's own path explicitly and logs every
  stop. The Vendo's colliders have no SurfaceMaterial in the game's own prefab, as in the Indoor Range: bullets stop on
  them with the global ballistic material and ProjectileCbHitSend's default impact effect, as they do there.
- **Wood and clay chips were never drawn.** The 2.7.1 game log has "No mesh data available for mesh ... on particle
  system ... Read/Write Enabled" 60 times: mesh-mode particles need CPU-readable meshes, and the effect meshes were
  uploaded non-readable. They are now loaded readable (a separate copy for the effects).
- **Dust and mist material.** 2.7.1 cloned the game's sparks material (MAT_SparksIndividuals: `_ALPHATEST_ON
  _EMISSION _SURFACE_TYPE_TRANSPARENT`): the alpha test cut the soft "smokey" dust away. The template is now scored
  (transparent, alpha blend, no alpha test, no emission), and the clone has alpha test and emission switched off.

## Revision 2.8 (extractor 2.8.0, plugin 2.8.0, cache format 7: re-extract)

The clay thrower (vault prop `ThingFlinger`, prefab `Thingflinger` in `assets_resources_objectids_toytargetstools`)
works, with H3VR's own panel operated through H3VR2's UI interaction. Analysis: `notes\analysis\h1_flinger.py`
(prefab dump -> `flinger_dump.txt`), `h1_flinger_ui.py` (panel -> `flinger_ui.txt`), `h1_flinger_assets.py`,
`h1_wrappers.py`; decompiled `FistVR.ThingFlinger` in `h3vr_src\part3.cs`, `OptionsPanel_ButtonSet`,
`FVRPointableButton`, `FVRPointable`, `VaultObject`, `EventModule` in `h3vr_src\part7.cs`.

**What H3VR's ThingFlinger is (facts from H3VR's script and data).** A `SignalsDevice` (an `FVRPhysicalObject`):
Rigidbody 5 kg, `IsPickUpLocked` false, `DistantGrabbable` true; the vault element is loose (not kinematic-locked), so
it is grabbable and throws from wherever it stands. It does **not** hold clay pigeons of its own: it is a "thing
flinger". The player puts any physical object on the tray on its top and presses SCAN OBJECT: `AttemptToScanObject`
runs `Physics.OverlapBox(ScanningBed.position, ScanningBed.localScale * 0.5, ScanningBed.rotation, LM_Scan (layers 0
and 10), triggers included)`; the first collider whose attached rigidbody is an `FVRPhysicalObject` (not the thrower
itself) with a known ItemID is scanned (`VaultSystem.ScanObjectToVaultFile`, relative to the object itself, so its
offset is zero) and beep 0 plays; otherwise "nothing scanned" and beep 1. A held object scans as an empty buffer while
the thrower still counts as loaded. The original object stays where it is (H3VR spawns a hidden copy into the device).
The default vault scene (`Friendly45Default` / `Friendly45DarkDefault`) has no object contained in the thrower (every
`VaultObject.IsContainedIn` is -1) and no signal connections: H3VR starts with nothing scanned, and the vault's
`m_isSwitchedOn` True only calls `BeginProgram(0.1)` after 0.1 s, which logs "CANNOT START PROGRAM". The two clay
pigeons lie on the folding table beside it for the player to scan. Vault flags (both levels): elevation index 3,
velocity 3, spread 3, auto delete 4, program length 3, wave size 0, time between waves 2.

| Control (panel row) | H3VR label | Values (from the buttons' own labels = the script's tables) | Default (vault) |
| --- | --- | --- | --- |
| Launch Elevation | degrees | 0, 15, 30, 45, 60, 75, 90 | 45 |
| Launch Velocity | m/s | 1, 3, 6, 10, 15, 25, 50 | 10 |
| Launch Spread | "degress" (sic) | 0, 0.1, 0.5, 1, 5, 15, 30 | 1 |
| Auto Delete | sec | 1, 2, 3, 4, 5, 10, 30 | 5 |
| Program Length | waves | Infinite, 1, 2, 3, 5, 10 | 3 |
| Wave Size | num targets | 1, 2, 3, 4, 5, 6, 10 | 1 |
| Time Between Waves | sec | 1, 2, 3, 4, 5, 6, 10 | 3 |
| SCAN OBJECT | | scan the tray | |
| START (5-10 sec delay) / START NOW | shown only when something is scanned and no program runs | first throw after Random.Range(5, 10) s / 0.1 s | |
| STOP | shown only while a program runs | ends it (beep 1) | |
| CLEAR TARGETS | always shown | destroys every live copy (beep 1) | |

Rules (`ThingFlinger` code, re-implemented in `src\Flinger.cs`): every value button calls `Button_SetX(i)` (beep 0) and
its set's `SetSelectedButton(i)` (the persistent calls of H3VR's `Button.onClick`, read from the bundle). Per frame:
the barrel `MoveTowards` the chosen elevation at 90 degrees per second and is set to `localEulerAngles (-elevation, 0,
0)` (at level start it swings from 0 to 45 in 0.5 s); `TargetRoutine`: a program is `ProgramLength - 1` further waves
(infinite for index 0) of `WaveSize` targets 0.2 s apart, `TimeBetweenWaves` between waves (so one target per wave and
1 s gives a throw every 1.2 s plus a frame), then it switches off and the panel updates. `FireTarget` (once per frame
at most): H3VR's fire sound (`AudEvent_Fire`: 4 clips, volume 0.2, pitch 1.40-1.43, pool Generic, at the muzzle, after
distance(head, thrower) / 343 s); a copy of the scanned object at the muzzle, turned to the muzzle, then turned by
`(insideUnitCircle x 3 summed) x spread` as (pitch, yaw) degrees in its own space; velocity = its forward x the launch
velocity (no spin); kinematic lock off; grenades, molotovs, and the like are armed (`AutoSplode`, `RemoteIgnite`). Each
copy is destroyed after the auto-delete time (`Object.Destroy` of its root; H3VR's `UberShatterable` leaves the shards as
children of the root, so they go with it). There is no cap: H3VR's settings allow at most about 100 live copies (waves
of 10 every 3 s, 30 s auto delete). Beeps (`AudEvents_Beep`, pool GenericClose, at `PanelSoundOrig` = the screen):
beep 0 pitch 1.4, beep 1 pitch 1.2, both volume 0.2. Not rebuilt: H3VR's Gameplanner signal input (`InputPorts[0]`
fires a target), `EventModule` receivers (H3VR's event links between devices), `AudioImpactController` impact sounds.

The panel (`H3VR_Flinger_Arm/H3VR_Flinger_Screen/Canvas`): world-space canvas 1000 x 730 units at 0.000513 m (0.51 x
0.37 m), tilted 30 degrees toward the player behind the thrower, CanvasScaler reference 100 px/unit, dynamic 2; rows
`0_Title` (H3 logo, "Place object on scanner, hit 'SCAN OBJECT', set desired options, then hit 'START'"), `1_Scanning`
(SCAN OBJECT, the scanned-object label: empty, or "Scanned Object: " + H3VR's DisplayName), `Settings` (the seven
rows; hidden while a program runs), `8_StartStop`. Sprites: `MeatFortressMenu9Slices` (BC7 1024, 9-slice, border 24)
and `H3LogoButton(White)`; texts in Roboto Slab Bold (buttons) and Regular (labels), size 24. H3VR's interaction:
`FVRPointableButton` (the hand's pointer, range 2 m; trigger down invokes `Button.onClick`); hover color lerps from
`ColorUnselected` (0.572, 0.421, 0, 0.472) to `ColorSelected` (1, 0.736, 0, 0.472) at 5 per second; in a button set the
chosen button's unselected color is the set's `SelectedColor` (1, 0.736, 0, 0.472), the others `UnSelectedColor`
(0.572, 0.421, 0, 0.472), hover `HighlightedColor` (1, 0.844, 0.409, 0.472). The offline picture
`cache\previews\thrower_panel.png` draws the panel from the cache (starting state).

Thrown clay pigeon (H3VR's `ClayPigeon_Regulation`/`_Oversized`): 0.1 kg, drag 0.45; integrity 1000; projectile x1000
(any bullet breaks it); collision (min(speed, 10) x 5 for static ground - 20) x 40, so it breaks on landing at 9 m/s or
more; 4 shards (0.05 kg). The mod's existing `F45Shatter` applies to every copy.

**How H3VR2 does in-world panels (from `port\src` and the Indoor Range's scene tree, `indoor_tree_full.txt`).** World
panels (VendOS apps, the pause and wrist menus, the debug menu, paper target display) are UGUI world-space canvases
with `GraphicRaycaster` + XRI 3.3's `TrackedDeviceGraphicRaycaster` + `UiInteractorsVisibility` (+ `CanvasScaler`,
`CanvasGroup`). Each hand (`Left/Right Controller`) has an XRI `NearFarInteractor` (the UI ray, with a curve visual) and
an `XRPokeInteractor`; XRI's `XRUIInputModule` turns them into pointer events (`TrackedDeviceEventData`), which
`TrackedDeviceGraphicRaycaster` ray-casts (or sphere-casts for the poke) against the canvas's graphics. Buttons are
UGUI `Button`s with `Footlong.SharedUI.ReactiveButton` (FMOD hover / click / exit events on pointer enter / click / exit)
and sometimes `XRPokeFollowAffordance`. `UiInteractorsVisibility` registers the canvas with the player's
`UiInteractorsManager`, which switches the ray objects on while the head is within 2.5 m of a registered canvas and
looking within 45 degrees of it, and the poke within 0.5 m, unless that hand holds or hovers an interactable.
`VolumetricUI` (wearables menu) plays a 0.3 haptic when an element is hovered.

**Mechanism used.** The panel is built at runtime exactly that way (no asset bundle needed): a world-space `Canvas` on
the thrower's body at H3VR's canvas pose and scale, `CanvasScaler` (H3VR's values), `GraphicRaycaster`,
`TrackedDeviceGraphicRaycaster`, `UiInteractorsVisibility` (far and near), on the layer of the game's own tracked-device
canvases, event camera = the head camera. H3VR's 139 panel objects are rebuilt in order with their RectTransforms,
`Image`s (H3VR's sprites from the cache, `Sprite.Create` with H3VR's rect, pivot, pixels per unit, and 9-slice border),
and texts as `TextMeshProUGUI` with H3VR's own Roboto Slab (the font data written to `cache\ui\*.ttf`, loaded with
`TMP_FontAsset.CreateFontAsset(path)` as a dynamic SDF font; when TMP's mobile SDF shader is not in the player, the
game's own TMP font shader is used for it; when the font cannot be made, the game's UI font; the log line
"clay thrower: ... fonts: ..." says which). Buttons get `F45PanelButton` (pointer enter / exit / down / up / click),
which re-runs `FVRPointableButton`'s colors and invokes H3VR's persistent calls; button sets are `F45ButtonSet`. So the
game's own ray and poke hover and click them with no patch. H3VR's beeps play on click; on hover the game's own hover
sound (the FMOD event copied from a loaded `ReactiveButton`) and a 0.3 haptic tick on the nearer hand. Cloning a game
prefab was not used: no loaded H3VR2 panel matches H3VR's layout, and the components above are all a panel needs.

**Thrown copies.** `LevelBuilder.BuildSet` (refactored out of `Bodies`, `BuildBreakables`, `BuildGrabbing`) builds a
body set from the cache; the level build uses it for all bodies, the thrower for one prop (`SpawnPropCopy`: the scanned
prop's root and shard bodies, moved to the muzzle pose, kinematic locks off), so a copy has the same renderers,
colliders, `F45Shatter`/`F45SodaCan`/`F45Steel`, hit relays, and grabbing as the level's props. Every prop root carries
`F45Prop` (cache path, H3VR id, H3VR DisplayName), which is what the scan looks for; copies can be scanned again. H3VR2
items (guns, magazines, rounds: a `SerializableObjectRoot` with an `ItemDef`) are scanned too and thrown as fresh items
through `Items.SpawnItemAsync` (as the Vendo spawns), velocity set on all their bodies. Copies live under the level's
`Thrown` object; auto delete and CLEAR TARGETS destroy the root and every shard body of the copy. Safety cap: 128 live
copies (the oldest goes first; H3VR's settings never reach it). The bullet box (2.7.1) covers the whole level; nothing
else deletes rigidbodies. Everything is destroyed with the scene; `F45Flinger.Current` clears.

**What differs from H3VR.** Grenades and other throwables are not armed when thrown (H3VR2's `HandGrenade` has no
public arming call); thrown items are fresh (H3VR's vault copy kept rounds, attachments); a flung Destructobin has no
bin trigger; the Gameplanner signal port and EventModule are not rebuilt; the thrower's impact sounds are silent (as for
every prop). The hover and click feel is H3VR2's (ray or poke, hover sound, haptic) rather than H3VR's pointer laser;
the 2 m pointing range of H3VR does not apply (H3VR2's ray range does). Labels are TextMeshPro, so line metrics may
differ slightly from Unity's legacy Text.

**Self-test (stage "clay thrower checks", 240 s; `src\AutotestFlinger.cs`).** Buttons are pressed through the game's
UI path: a ray through the canvas's `TrackedDeviceGraphicRaycaster` from 0.4 m in front of the button, the topmost
graphic must belong to that button, then the input module's enter / down / up / click / exit events
(`ExecuteEvents`). Checks: thrower built with its panel; every H3VR control (components, 53 buttons, 7 sets with as
many buttons as values); starting state (vault indices, nothing scanned, START/STOP hidden, label empty); barrel at
45; thrower loose and grabbable; SCAN with an empty bed finds nothing; a clay pigeon put on the tray is scanned (label
"Scanned Object: Clay Pigeon Small"); all 48 value buttons set their value and light; START NOW with one wave of two:
two throws 0.2 s apart, program ends; launch speed 10 m/s along the muzzle, 45 degrees up (spread 0); the first
pigeon shot in the air (.45 ball through the hit relay) breaks; the second lands by H3VR's collision rule and is gone
with its shards after the 3 s auto delete; START waits 5-10 s and STOP ends it; automatic mode (infinite, waves of 1,
1 s) throws every 1.2 s and stops on STOP; a thrower turned 90 degrees throws along its own muzzle; CLEAR TARGETS
removes every copy. Pictures `thrower_panel` (0.55 m in front of the panel), `thrower`, `thrower_pigeon_flight`. After
the return to the Hub: "nothing of the clay thrower left".

**Only the headset can confirm:** that the game's ray and poke actually show and click on this canvas (XRI's
interactor UI settings, `UiInteractorsManager` registration), the hover sound and haptic, how Roboto Slab renders
through TMP in the player, the panel's readability and size in the headset, and the feel of throwing (ranges match
H3VR's numbers).

**Status:** run on the desktop in 2.8 (see 2.8.1).

## Revision 2.8.1 (plugin 2.8.1; extractor 2.8.0 and cache format 7 unchanged)

First desktop run of 2.8: day 72/3, night 74/3, no exceptions. Panel, fonts (Roboto Slab via TMP's own
`TextMeshPro/Mobile/Distance Field`), scanning, all 48 value buttons, START NOW, launch speed and direction, a pigeon
shot in flight, automatic mode, and the turned thrower passed. The three failures were the self-test's, not the mod's:
- **Check 63 (pigeon left alone).** The detail printed "collision: ?" because the pigeon had been auto-deleted and a
  destroyed Unity object compares equal to null, so the check failed on its own reference. The logged path (y 4.64 ->
  -0.49 at 6.1 m/s, then no further sample) is a pigeon still falling toward ground below y 0 downrange of the pad (the
  range falls away; the pad base is at -0.89), not one falling through: thrown copies are built by the same
  `BuildSet` as the level's props (colliders on layer 0, solid, enabled, convex, colliding with the level's layer 3,
  as the pot-drop check shows). The check now samples every frame while the copy exists (broken, came to rest, last
  position), compares the rest height with the level ground under it (`OnGround`), and passes when the pigeon either
  broke by a recorded collision or came to rest on the ground, and was then deleted with its shards.
- **Check 64 (START).** The preceding picture's one-throw program was still running (it ends 0.2 s after the throw;
  the picture was taken 0.12 s after it), so START was hidden, as H3VR hides it while a program runs; the 0.08 s
  "delay" was that program's timer. The mod shows START / START NOW again once a program ends (check 60 confirms).
  The check now waits for the program to end first (`WaitIdle`).
- **Check 67 (CLEAR TARGETS).** "via Backing" is the button's own child image named Backing (every H3VR button has
  one); the check already required the top hit to belong to the button. It failed on `before >= 3`: the settings
  presses before it went to a hidden Settings panel (the turned thrower's program was still running), so only one copy
  existed. It now waits for the program to end, and every settings press in the stage is recorded; any failure fails
  the check. New check "every shown button is the top hit of the UI ray over it" (all shown buttons after the scan,
  with START / START NOW shown), and the START NOW check also requires STOP to be the top hit while running.

## Revision 2.8.2 (plugin 2.8.2; extractor 2.8.0 and cache format 7 unchanged)

2.8.1's run (day 72/4, night alike): "every shown button is the top hit" failed for START and START NOW (top hit the
row `8_StartStop`); STOP was not the top hit while running; START (5-10 s) could not be pressed; three settings presses
hit a "Backing" that belonged to nothing.

**True hierarchy and order** (cache nodes, as built; sibling path in brackets):
`Canvas` > `Backing` [0] (1000 x 730, the whole panel, raycast) > rows `1_Scanning` [1], `0_Title` [2], `8_StartStop`
[3], `Settings` [4] (no graphic). `8_StartStop` (row image 1960 x 120 at scale 0.5, raycast) > `BTN_Start` [3.0] (TMP
text 270 x 35 at scale 2 = the button, raycast) > `Backing` [3.0.0] (1000 x 180 at 0.28: the button's tinted plate,
raycast), `LBL_ScannedObjectTitle` [3.1] ("Start/Stop:", raycast, its rect x -967..-490 overlaps START NOW's -591..-253),
`BTN_Stop` [3.2] > `Backing`, `BTN_ClearTargets` [3.3] > `Backing`, `BTN_StartNow` [3.4] > `Backing`. A settings row,
`Settings/2_LaunchElevation` [4.0]: row image (raycast) > `BTN_Selection_0` [4.0.0] > `Backing`, `BTNSet_Cat` [4.0.1]
(no graphic), label [4.0.2] (raycast), six more buttons [4.0.3-8] each with its `Backing`. Every button is drawn after
(above) its row, and its Backing is its own child, so in a drawn panel each button's graphics are on top.
H3VR never used these raycast flags: its pointer (`FVRPointable`) ray-casts colliders, and its UI `Button`s have
`interactable 0`.

**Cause.** XRI's `TrackedDeviceGraphicRaycaster.ShouldTestGraphic` skips a graphic whose `depth` is -1 ("not processed
by the canvas"), which is every graphic activated since the canvas last drew (depth is assigned when the canvas batches
at the end of the frame). The self-test ray-cast in the same frame as the change: right after SCAN (START / START NOW
just shown: the row image under them was the top hit), right after START NOW (STOP just shown), and right after
`WaitIdle` returned in the frame the program ended (START and the whole Settings subtree just shown again: the top hit
was the row image or the canvas's root `Backing`, which belongs to no button). 2.8.1's "START NOW pressed via Backing"
in the CLEAR TARGETS line was the CLEAR press (always shown); the START NOW press there failed silently, which is why
only one copy existed. A real hand meets the same one-frame window (a trigger press in the very frame a button
appears goes to the row), and in any frame every row image, label, and the title was a raycast target with no handler.

**Fix (panel).** After the buttons exist, every graphic that belongs to no button and is not the panel's full-size
backing is made a non-target (`raycastTarget` false): 7 row images, the labels, the title's logo and text. The root
`Backing` stays a target so the ray rests on the panel, under everything (`F45Flinger.PanelBacking`). The log line
"clay thrower: ... UI raycast targets: ..." gives the counts. Inherent and documented: a button shown this frame is
raycast from the next frame on (the same for every UGUI panel in the game); during that frame only the panel backing
can be hit there, never a row or label.

**Self-test.** `WaitReady` waits (game time, real-time limit) until no program runs (when asked) and until the canvas
has drawn every shown button (`depth != -1` on each of its own graphics: exactly XRI's condition), and the check lines
say when it had to wait and for what. The top-hit check runs in three states, nothing scanned / scanned and idle /
program running, at five points per button (center and four corners inset 15 % of the union of its own graphics'
rects, i.e. its text and Backing), and also fails on any shown raycast target without a handler other than the panel
backing. STOP is tested at five points during the START NOW program once drawn; START must be the top hit again after
STOP. Every settings press waits for `Ready` first; START NOW presses whose result was discarded now count as
failures in the CLEAR TARGETS line. The log dumps `8_StartStop` and `Settings/2_LaunchElevation` as the raycaster sees
them (each graphic's sibling path, raycast flag, depth, rect, owning button). The ray results are ordered by depth then
XRI's index (stable), as the EventSystem orders one canvas's hits.

## Revision 2.9 (plugin 2.9.0; extractor 2.8.0 and cache format 7 unchanged: no re-extract)

Each pickup prop is held the same way every time, with a hand pose borrowed from an H3VR2 item, tunable by the player
in a text file. Code: `src\Grips.cs` (F45Grips), `src\AutotestGrips.cs`; analysis: `notes\analysis\h2_grabpoints.py`
(dumps every GrabPoint of item bundles with its HandPoseAsset's palm pose, and the item's renderer and collider boxes),
output `h2_grabpoints.txt`.

**How H3VR2 holds an item (port\src).**
- `Footlong.GrabPoint` (a MonoBehaviour on a child of the item) holds `mainPose` (a `HandPoseAsset`: `leftHandPose` and
  `rightHandPose`, each 26 bones, bone 1 = the wrist in grab-point space, so the mirroring is authored per asset),
  `alternatePoses` (blended poses), a grab shape (private `shape`: Point, Cylinder, Edge, Ball, BoxEdges; Cylinder and
  Edge run along the grab point's forward for `shapeLength`; `shapeRotationRounding` snaps the hand around it),
  `poseMatching` (Wrist or Controller), `holdPoseInfluence`, `allowHandedness`, `rotationWeighting`, grip `audio`/`haptic`.
  It has no Awake/OnEnable, so one can be added at runtime.
- `Interactable.grabPoints` is a serialized list; `AddGrabPoint` / `RemoveGrabPoint` change it at runtime. With at least
  one grab point the hand's hover (`GetBestInteractableAndGrabPoint`) and its grab use `GetBestGrabPoint`: distance from
  the hand's hover point to each grab point's shape, weighted by how close the hand's palm rotation is to the pose's.
- Holding (`InteractionHand.TargetItemPosition/Rotation`, Wrist matching): the item is moved so that
  `grabPoint * GetPalmHoldPose(hand)` (shape offset, then the pose's palm: wrist * palm bone, plus (0, -0.024, 0.0191) in
  the palm frame, then the blended hold offset) lands on the hand's unanimated palm; `grabInfo.easeIn` blends there from
  where it was grabbed. `HandAnimator.SetGrab(grabPoint)` shows the grab point's blended pose on the hand.
- Distance grab (`InteractionHand.DistanceGrab`): `Throwable.preferredGrabPoint` or `GetBestGrabPoint`, then `ForceGrab`
  with it, `easeIn` 1, and the item is teleported to the target. The mod's `DistanceGrabFix` (2.6) returns at once when
  `grabInfo.grabPoint` is set, so with a grab point the game's own path brings the grip to the hand; props without one
  (switched off, standees, thrower) still get 2.6's pull.
- Poses live in the item bundles or in shared `footlong.base_dedup_*` bundles (the plate pose `_Generic_ThinPlate` is in
  `footlong.base_dedup_a98c8278`); they load with the item's prefab. The plugin loads the prefab as the game does,
  `ItemDef.Prefab.GetHandleAsync()` (polled, never waited on), reads it without instantiating it, holds the
  `ObjectHandle` while the level is up, and releases it in `F45Grips.OnDestroy` (the level's object, destroyed with the
  scene); nothing of it is copied into the mod or the cache.

**Candidates considered** (renderer sizes from the bundles; palm poses in `h2_grabpoints.txt`):

| Item | Grip | Size | Verdict |
| --- | --- | --- | --- |
| LootItem_JuiceGlass `_Grab` (pose LootItem_JuiceGlass_Grab) | Cylinder on the axis, 4 snaps | 70 mm across, 130 mm tall | **can**: same diameter as the can (70 mm), the game's own hold of a cylinder this size |
| LootItem_Thermos `_GrabPoint` (Module_Generic_Handle1) | Edge, handle | 69 x 249 mm, handle | a handle grip, not a body grip |
| LootItem_CoffeeMug / BeerMug (HandleGrab, HandleGrab_Side) | Edge, handle | 80-100 mm | handle grips; the props have no handle |
| Grenade_M84Stun `_MainGrab` (M84Grenade_MainGrab) | Point | about 60 x 132 mm | a grenade's spoon hold (thumb on the lever); wrong for a can |
| Grenade_M67 `_MainGrab` (M67Grenade_MainGrab) | Point | about 60 mm ball | a ball hold |
| LootItem_Bowl_Small / Bowl_Large `_Grab` | Cylinder, 4 snaps | 140 x 70 / 210 x 85 mm | cup hold under a shallow bowl (palm 46 / 80 mm from the axis); the pots are 180 / 300 mm tall flower pots, too deep for it |
| LootItem_Plate_Small / Plate_Large `_Grab1-4` (`_Generic_ThinPlate`) | Edge 60 / 150 mm, 4 around the rim | 180 x 25 mm / about 270 mm | **pigeons, 10-inch plate** (disc edge), and **pots** (the same edge grip turned upright on the rim: thumb outside, fingers inside) |

Standee (0.75 x 1.62 m board, 20 kg) and clay thrower (0.66 x 1.0 x 1.2 m machine): no single sensible grip; free hold.

**Grab points built** (computed at runtime from both geometries; values from the cache and the dumps, prop frame,
meters; the log line "grips: <id>: first setting" gives the exact ones):

| Prop | Borrowed | Rule | Grab point (copy 0) | Copies |
| --- | --- | --- | --- | --- |
| SodaCanSarge (70 x 110 mm) | LootItem_JuiceGlass / `_Grab`, shape kept (Cylinder, 4 snaps) | on the axis at the glass's height fraction (38.5 %); rotation = the glass's, axis to axis | (0, -0.012, 0), (-90, 0, 0) | 1 |
| ClayPigeonSmall (110 x 25 mm) | LootItem_Plate_Small / `_Grab1`, Point | 5 mm in from the edge, 2.5 mm above the top of the widest band, as on the plate | (0.050, 0.0025, 0), (0, 0, 120) | 8 about y |
| ClayPigeonLarge (275 x 62 mm, scale 2.5) | LootItem_Plate_Large / `_Grab1`, Point | same | (0.1325, 0.0025, 0) | 8 about y |
| SteelPlate10InchRound (254 x 10 mm, axis z) | LootItem_Plate_Large / `_Grab1`, Point | same, normal = z | (0.122, 0, 0.0075), (90, 0, 0) | 8 about z |
| ClayPotSmall (180 mm, scale 0.6) | LootItem_Plate_Small / `_Grab1`, Point | the plate edge turned upright: plate edge -> pot up, plate top -> out of the wall; 5 mm below the rim top, 2.5 mm outside the outer wall | (0.092, 0.085, 0), (0, 180, -150) | 8 about y |
| ClayPotLarge (300 mm) | same | same | (0.152, 0.145, 0) | 8 about y |

Mapping: for a disc, the item's frame (x = radial to its grab point, y = its normal, z = x cross y) is mapped onto the
prop's (x = `Side`, y = the prop's thin axis, z = x cross y); for a pot rim the item's x goes to the pot's up axis and its
y to the pot's outward radial. The plate item's own numbers (inset 5 mm, 2.5 mm above its top) come from its bounds and
grab point at runtime. Offline check (scratch simulation of the same math with the dumped palm poses): the palm lands
24 mm from the can's axis (the glass: 24 mm in a 35 mm radius, i.e. the game's own fit), 15 mm in from the disc edges, and
inside the pot rim with the thumb side outside. Grab points have lossy scale 1 (child scale 1 / the prop's scale), so
the poses stay in meters on the scaled pigeon and pot. Both hands use the same grab point; the pose asset supplies the
left and right hands (mirror authored by the game). Thrown copies of a prop get the same grab points
(`BuildGrabbing` registers them).

**Settings file** `<plugin folder>\Friendly45Range.grips.json` (next to the DLL; `tools\install.py` copies only the
DLL, README, and tools\, the extractor writes only into cache\, so neither touches it; install.py says it was kept).
Written on the first level load once the borrowed prefabs are in (the computed defaults), and again only when an
entry for a present prop is missing (the user's values are kept; a file that does not parse is never overwritten).
Per prop id: `enabled`, `item`, `grabPoint`, `shape` (point | borrowed), `position` [m] and `rotation` [deg, Unity Euler]
of copy 0 in the prop's frame (null = compute), `axis` and `copies` (grab points turned about that prop axis through
its origin), `move` [m] and `turn` [deg] (nudges in the prop's own axes: the prop moves by `move`, and turns by `turn`
pivoting at the grip; grab point = (R(turn)^-1 * rotation, position - move)), `about` (written by the plugin: which way
the axes point for that prop). One grab point for both hands (no per-hand values: the asset holds both). Polled once a
second (real time) while the level is loaded; a changed entry is validated (numbers finite and bounded, the item
found, the grab point present with a pose, copies 1-32) and applied to every prop of that id not being held; held ones
get it when let go (`OnLastDrop`). A rejected entry keeps the previous setting (or the free hold) and is logged with
the reason; an unreadable file keeps everything as it was. A changed `item` is loaded on demand.

**Self-test (stage "grab and bin checks", limit raised to 300 s).** For every prop kind with a grab point: a direct
grab with the right hand (`InteractionHand.ForceGrab(interactable)`, the hand's own Grab: grab point chosen by
`GetBestGrabPoint`) and a distance grab with the left (`DistanceGrab`), each must end (3 frames in a row within 2 s of
game time) with the palm within 10 mm and 3 degrees of `grabPoint * GetPalmHoldPose(hand)`, the grab point one of the
prop's, the hand animator showing it with the borrowed pose, and the mod's pull not used; the line logs the item, grab
point, and pose asset. Pictures `grip_<id>_a/_b` of the held prop from two sides when the hand model is drawn by a
camera with the head camera's mask (logged either way, with the renderers found). The settings file is copied to the
self-test's folder and edited there (never the player's): `move` y + 0.02 on the can must move its grab point 20 mm
down its axis and the next grab must still fit; `enabled` false on the 10-inch plate must remove its grab points and give
a free-hold grab, and 2.6's "a distance grab brings the prop into the hand" runs there unchanged (the mod's pull);
then back on the player's file, as it was. A pot held by its grab point and shot must release the hand; a standee must
be dynamic while held and kinematic where let go. The bin check follows unchanged.

**Only the headset can confirm:** that each borrowed pose looks right on these props (finger contact, the can's
height, the rim pinch on the pots, which way the thumb goes on the discs), the feel of the 8 rim grips (which one the
hand takes), the axis descriptions in the file's `about` lines (worked out from the pose data), and the grip sounds.

## Revision 2.9.1 (plugin 2.9.1; extractor 2.8.0 and cache format 7 unchanged; self-test only, the grips are unchanged)

2.9's desktop run (day 83/7, night 85/7): every prop held by its own grab point with the borrowed pose shown, but
"palm 0.0 mm and 180.0 degrees" after every distance grab, the prop meters from the palm after every direct grab, and
the large pot dropped by the distance grab.

**The 180 degrees is the measuring stick, not the grips.**
- The can's grip is an exact copy of the game's juice glass grip: the same pose asset and the same grab-point
  rotation in the body (-90 degrees about x, logged), on a cylinder of the same 70 mm diameter. If the can were held
  backwards, the game's own glass would be held backwards too.
- `InteractionHand.TargetItemRotation` (Wrist) is `palm * Inverse(grabPoint * hold) * item`. Once applied,
  `grabPoint * hold == palm` exactly, so a correct palm frame always reads 0 degrees. The test computes
  `Quaternion.Angle(grabPoint.rotation * GetPalmHoldPose(hand).rotation, animator.GetUnanimatedPalmRotation())`.
- `Quaternion.Angle` returns exactly 180.0 only when the dot product is 0. The same 180.0 came for two different pose
  assets, both shapes, and both hands. Only a zero quaternion produces that.
- `HandAnimator.GetUnanimatedPalmRotation()` is `transform.rotation * defaultPalmPose.rotation`, and `defaultPalmPose`
  is set only in `HandAnimator.Start`. A hand whose Start never ran has a `default(Pose)`, so its rotation is
  (0, 0, 0, 0), while its palm position is the hand's origin. That fits "0.0 mm" (the target position does not depend
  on the palm rotation).
- Numeric check (scratch `angle_proof.py`, the game's formulas, the glass's right-hand palm rotation):
  - with a real palm frame, the reading is 0.0 degrees;
  - with a zero palm frame, it is 180.0 degrees, and the game's own target rotation is itself (0, 0, 0, 0).
- This is consistent with the run's other facts:
  - the props were still held after 2 s with no button pressed, so `InteractionHand.Update` (`CheckIfShouldDrop`)
    never ran;
  - `grabInfo.easeIn` never rose (it rises only in that Update, by (1 - e) * 8 dt per frame);
  - the hand renderers were not drawn.

Conclusion: in that desktop session the game's hands were not running (no headset). The construction is not flipped.
2.9.1 proves this on the next run instead of asserting it.

**How a direct grab brings an item into the hand** (port\src):
- `Grab` records the item's pose relative to the hand (`interactablePos` and `interactableRot`) and sets `easeIn` to 0.
- `InteractionHand.Update` raises `easeIn` toward 1 (about 95 % in 0.4 s).
- `TargetItemPosition` and `TargetItemRotation` blend from the recorded offset to the grab-point pose by `easeIn`.
- `Throwable.OnFixedUpdate` drives the body toward that target by velocity. A target more than 2 m away in one step
  zeroes the velocity and teleports the body, but only within 3 m of the head plus the item's size.
- There is no joint and no affixment. A direct grab happens where the hand touches the item (hover overlap). With
  `easeIn` stuck at 0, the item stays at its recorded offset, which is why it stayed 3-10 m away in the 2.9 test.

**Large pot.** The untracked hands lay at y 0.24. The large pot hangs 0.145 m under its rim grip with a 0.15 m
half-height, so the distance grab teleported it partly into the ground; the depenetration impulse counts as a hard
collision under H3VR's rule. The new test logs whether it broke. No distance-grab size or mass limit exists in the code
(`autoDropDistance` is infinite by default).

**Self-test changes:**
- The hand state is logged before and after: object active, InteractionHand and HandAnimator enabled, palm-frame
  length, palm position, whether the hold update runs, the renderers (enabled, active, layer), and which cameras draw
  the hands' layers.
- Inactive hand objects and disabled InteractionHand/HandAnimator are switched on for the grip checks, as in a headset
  session, and put back at the end (a `finally`).
- A hand lying under 0.7 m above the ground is raised to 1 m through its controller transform, and restored.
- Each grab sets the hand's own `doNotDrop` timer, so the game's Update does not drop the prop for want of a pressed
  grip on a desktop without controllers.
- **Measuring stick:** LootItem_JuiceGlass is spawned through `Items.SpawnItemAsync` and put through the identical
  direct and distance grab. It must pass before the props are judged.
- A direct grab now brings the prop to the hand first (8 cm in front of the palm, as it lay), then calls `ForceGrab`;
  the game's ease-in does the rest.
- Each measurement also requires unit-length palm and hold quaternions, and logs `easeIn`, whether the hold update
  ran, and whether the prop broke.
- Grip pictures switch the hand renderers on and add their layers to the picture camera's mask, two angles per prop,
  then restore them.

Tolerances are unchanged (10 mm, 3 degrees).

## Revision 2.9.2 (plugin 2.9.2; extractor 2.8.0 and cache format 7 unchanged; self-test, plus a collision note)

2.9.1's day run: 85/6. With the hands switched on, the 180 degrees went (unit frames, ease-in 1), and the grip
pictures show the gloved hands. What remained:

**1. The 10 mm / 3 degree bound was a guess, tighter than the game's own hold.** The game's juice glass, after a direct
grab, read 7.3 mm / 7.7 degrees. The props read alike: can 7.4/5.7, small pot 8.9/2.8, pigeons 7.3/10.1 and 7.4/4.2,
plate 5.0/2.7. The game's velocity-driven hold settles a few mm and degrees off the ideal, through gravity and the
hold spring. Now:
- Every grab is measured after the same settle time: 2.0 s of game time, with no early exit. 2.9.1 measured some
  grabs at 0.5 s and others at 2 s.
- Two game items are spawned as measuring sticks, one per borrowed pose: LootItem_JuiceGlass (the can's pose) and
  LootItem_Plate_Small (the plate-edge pose for the pigeons, the plate, and the pots).
- A stick's own check fails only when the item is not held by its grab point with its pose, has degenerate frames, or
  reads over 25 mm / 20 degrees.
- Each prop must be within the stick of the same pose asset plus 5 mm and 5 degrees, in the same grab type (direct or
  distance), and never over 25 mm / 20 degrees.
- The prop's and the stick's numbers are logged side by side with the limit.
- The file-edit check uses the glass's limit.

**2. The large pot broke on a direct grab. Cause: the test, not the grip.**
- The 2.9.1 log shows that raising the hands did not hold. Both palms were back at y 0.16 m, about 6 cm apart (the
  untracked controllers are written back to the device's empty pose every frame).
- The test put the 30 cm pot's center 8 cm in front of the palm. That put it into the ground and around the other hand;
  the push-out counts as a hard collision under H3VR's rule.
- Now the pose drivers on each hand's chain (PoseDriver, TrackedPose, XRController, ControllerPose by type name) are
  switched off for the checks. An `F45HandHold` (execution order -32000; FixedUpdate, Update, LateUpdate, and
  onBeforeRender) keeps each controller 1 m above the ground, 35 cm in front of the head and 30 cm to its side (left and
  right apart). Everything is restored afterwards, and the chain of behaviours is logged.
- A direct grab puts the item, as it lay, with its near side 30 mm in front of the palm and its bottom at least 2 cm
  above the ground. The log says what its box overlapped there.
- A shattered prop's last damaging collision now names the other collider (and whether it is kinematic), and the grip
  lines print it.

**What H3VR does with a held breakable** (`notes\analysis\h3vr_src`):
- `UberShatterable.OnCollisionEnter` has no exemption for a held object, nor any grace period after a grab or a release:
  damage = (min(relative speed, 10) x other mass (5 when it has no rigidbody, clamped 0.1-10) - cut-off) x mult.
- `Shatter` releases the hand (`ForceBreakInteraction`).
- `FVRPhysicalObject` keeps a held object's colliders on Default; it moves them to NoCol only in a quickbelt slot.
- H3VR also eases a held object to its grip (`m_pos_interp_tick` / `m_rot_interp_tick` at Position/RotationInterpSpeed).

The mod's rule is the same as H3VR's (`F45Shatter.Collided`) and stays so. Swing-in speed of our hold:
- The game's ease-in target moves at about 8 x the remaining offset per second, so swinging a 30 cm pot through 90
  degrees moves its far side at most about 3 m/s at the start.
- The pot's rule (cut-off 20, x 40 against 1,000) needs 9 m/s against static ground in one hit, and does no damage
  under 4 m/s.
- So the ease cannot break a pot. A teleport into a static collider, whose push-out is not bounded by the ease, can.

**Remaining risk for players, not mitigated** (it would deviate from the game's own behaviour): `DistanceGrab`
teleports the item straight to the hold pose. If a player distance-grabs a large pot with the hand within about
30 cm of the ground (crouching, the hand low), the pot, which hangs about 30 cm under its rim grip, lands partly in the
ground, and the push-out can shatter it. H3VR flew distance-grabbed objects in by velocity instead. Watch for it in the
headset.

## Revision 2.9.3 (plugin 2.9.3; extractor 2.8.0 and cache format 7 unchanged: no re-extract)

**Headset report on 2.9.2: broken pots and cans show no cloud.** The chips (mesh particles) still showed; only the
billboard systems (the pots' `DustMinor`, the cans' `SodaExplosion_*` mist) were missing.

**Cause: the cloned particle material fades out with distance.** Billboards use a copy of a loaded game material on
`Universal Render Pipeline/Particles/Unlit` (2.7, 2.7.2). The candidates were scored only on transparency, alpha blend,
alpha test, and emission. The first one with the top score won, in `Resources.FindObjectsOfTypeAll` order. Both of the
game's always-loaded candidates in `footlong.base`, `gloomParticle` (alpha) and `emberParticle` (additive), carry
`_FADING_ON` (URP camera fading) with `_CameraNearFadeDistance` 3, `_CameraFarFadeDistance` 1.5, so
`_CameraFadeParams` is (3, -0.667). This was read from the bundle with `notes\analysis` tooling (scratch `pmats.py`).
URP's `CameraFade` is `saturate((eyeZ - near) * y)`, so:
- the cloud is fully visible within 1.5 m of the eye;
- it fades between 1.5 and 3 m;
- it is invisible beyond 3 m.

The 2.9.2 self-test logged exactly this template (`gloomParticle` of the game's `Gloom Particles Ambient`). Its pictures
are taken from 1.2-1.6 m, so the mist rendered brightly and the dust faintly. In the headset, pots and cans are shot
from more than 3 m, so nothing showed. The clone kept the template's keywords and parameters. No other path changed the
material: `Fx.cs`'s spawn path, the effect parent (the level's `Effects` object, not the prop), and the layer are the
same in the 2.8 `BuildSet` refactor as before. Whether 2.7.2 picked a different material first depended on what was
loaded and in what order. The choice was never deterministic.

**Fix (`src\Fx.cs`).**
- The template score adds 8 for a material with none of the view-dependent keywords (`F45Fx.ViewKeywords`:
  `_FADING_ON`, `_SOFTPARTICLES_ON`, `_DISTORTION_ON`, `_FLIPBOOKBLENDING_ON`, `_COLORADDSUBDIFF_ON`,
  `_COLOROVERLAY_ON`, `_COLORCOLOR_ON`, `_NORMALMAP`).
- Ties go to the ordinal-first name, so the choice is stable.
- Every billboard copy has those keywords switched off. The plain `_SURFACE_TYPE_TRANSPARENT` variant ships: 53 of the
  game's Particles/Unlit materials use exactly that set (`h2_material_keywords.json`).
- The copy's parameters are made neutral too, in case a nearby variant still has a keyword:
  - `_CameraFadeParams` (0, 1e6), `_CameraFadingEnabled` 0;
  - `_SoftParticleFadeParams` 0, `_SoftParticlesEnabled` 0;
  - `_DistortionEnabled` 0, `_FlipbookBlending` 0.
- The choice is now logged once per level in normal play ("particle shader: ..."), so a headset log shows it.

**Self-test (stage "behavior checks").**
- `BillboardsLive` checks every billboard system of the pot's dust effect at the 0.15 s picture, and of the can's mist.
  It requires:
  - the renderer is on and has live particles;
  - the material's shader is the one `F45Fx` chose, and the surface is transparent;
  - the blend the mod made it for: alpha SrcAlpha/OneMinusSrcAlpha, additive SrcAlpha/One;
  - no `_ALPHATEST_ON`, `_EMISSION`, or view keyword, and queue 2501 or higher;
  - visibility 1.0 from 0.3 m to 1 km by URP's own fade formula (`F45Fx.Visibility`).
- New checks:
  - "pot dust cloud: live particles, the intended particle material, visible at any distance";
  - "can mist: ... visible at any distance";
  - "can mist visible from 7 m". This takes pictures `can_mist_far_before` and `can_mist_far_015` of a third can from
    7 m, before and 0.15 s after a 5.56 hit. The patch at the cloud must change by 8/255 or more.
- `pot_break_far_before` and `pot_break_far_015` (a second large pot from 7 m, readings logged, not judged: the clay dust
  is a soft, short puff whose reading depends on the background).
- `pot_break_015`, `pot_break_040`, and `can_mist_015` are kept. `F45Fx.Describe` now prints gradient start colors and,
  per system, its blend and visibility at 1, 3, 10, and 50 m.

**Grip checks (AutotestGrips.cs) left as in 2.9.2.** The user verified the grips in the headset. On the desktop, the
2.9.2 hand pinning gives meaningless readings, even for the game's own items. Going back to the 2.9.1 handling is not a
cheap revert (no 2.9.1 source is kept), so the stage is unchanged and its failures on the desktop are expected.

**Only the headset can confirm:** the clouds at shooting distance, through the stereo path.

## Revision 3.0 (plugin 3.0.0; extractor 2.8.0 and cache format 7 unchanged: no re-extract)

Goal (the user's request): H3VR's lighting and fog 1:1, and a "Friendly 45" page in the Configure app with Shadow
Quality, Texture Quality, and Ambient Occlusion, using H3VR's option names, values, and defaults. AO is off by default.
Status:
- Done: the investigation below, fog (already H3VR's values; now checked exactly), the settings page and config, and
  Texture Quality (works).
- Not drawn yet: shadows and SSAO. They need a shader bundle that only the Unity editor can build (see "What the lead
  builds"). Their rows are shown dimmed until that bundle is present.

### What H3VR has (read from the player's H3VR install; Unity 5.6.7f1)

Scripts are decompiled with `_analysis/tools/ilx`; data is read with UnityPy. The readers are offline analysis
scripts kept outside the repository (`ggm.py`, `ppread.py`, `scenepp.py`, `uiopts.py`); each consumes every byte of its
object.
The scenes are level11 = `Assets/Scenes/Friendly45/Friendly45_New.unity` (day) and level39 = `Friendly45_Dark.unity`
(night).

**Rendering.**
- Player settings: Linear color space, Forward on every tier, FP16 HDR, single-pass stereo, linear light intensities.
- Head camera (`[CameraRig]Fixed/Camera (head)`): HDR, MSAA, near 0.02, far 3500, FOV 60.
- The camera has a PPv2 `PostProcessLayer` with volume layer TransparentFX, no anti-aliasing, and fog enabled. PPv2's
  fog pass runs only in Deferred, so it does nothing here.
- No other image effect is on the camera: no SSAOPro, global or height fog, Amplify effect, or volumetric fog anywhere
  in the two scenes or their shared assets.

**Lights.**
- Day: one directional light, color (1.8, 1.768, 1.681), intensity 1, Realtime, Soft shadows. Strength 1, resolution
  "use quality settings", bias 0.05, normal bias 0.02, near plane 0.2, culling everything, no cookie.
- Night: one spot light, color (1.006, 1.104, 1.2), intensity 1, range 5.53, angle 95, Soft shadows. Resolution High,
  bias 0.005, normal bias 0, cookie, culling all layers except 29.
- Neither scene has lightmaps or Enlighten (baked and realtime GI both off, no lightmaps). Night has a light-probe set;
  day has none.

**Ambient and reflections.**
- Day: Trilight, sky (0.612, 0.745, 0.847), equator (0.480, 0.543, 0.499), ground (0.383, 0.457, 0.313), intensity
  1.5. Reflection is Custom (EnvCapture1), intensity 1, 1 bounce. Sky is a 6-sided skybox rotated 243.9 degrees.
- Night: Skybox ambient, intensity 0.4, baked ambient probe about 0.004. Reflection is the generated skybox
  reflection.

**Fog (RenderSettings, the only fog H3VR has here).**
- Day: on, ExponentialSquared, density 0.0003, color (0.8745, 0.8902, 0.8980).
- Night: off.

**Post-processing.** `FVRSceneSettings` on `[SceneSettings_Hickock45]` holds `Vol_AO`, `Vol_Bloom`, and `Vol_CC`.
These are three global PPv2 volumes (weight 1, priority 0, layer TransparentFX), and they are the same in both scenes.
- `Post_CC_Default_Aces_Hickock` (ColorGrading):
  - HDR grading with the ACES tonemapper;
  - temperature 9.5, tint 0, saturation 3, contrast -15, post-exposure 1.0 EV, hue shift 0;
  - identity curves; channel mixer and lift/gamma/gain at their defaults.
- `Post_Bloom_Default` (Bloom): intensity 1, threshold 1, soft knee 0.5, diffusion 7, mobile-optimized.
- `Post_AO_Default` (AmbientOcclusion):
  - Multi-scale Volumetric Obscurance, quality Medium, intensity 0.5, radius 0.25;
  - thickness 2, ambient only, color black;
  - noise filter tolerance 0, blur tolerance -4.6, upsample tolerance -12.
  - Its component is disabled in the scene. `UpdateGlobalPostVolumes` switches it on when the option is On.

**Options (FistVR.PerformanceOptions, OptionsScreen_Quality, GM.RefreshQuality).** The panel is
`OptionsCanvas_3_GraphicsOptions`, titled "Graphics Options". Its rows, in order:
- "Select Level": Ultra, High, Medium, Low, Potato, Turbo Potato, Custom. Default High.
- "HDR Color Correction": Off, On. Default On.
- "Bloom": Off, On. Default On.
- "SSAO (CRAZY EXPENSIVE)": Off, On. Default Off.
- Shown only under Custom:
  - "Realtime Shadows": On, Off;
  - "Anti Aliasing (MSAA)": 8x, 4x, 2x, Off;
  - "Texture Filtering": On, Off;
  - "Realtime Shadow Resolution": 4, 3, 2, 1;
  - "Realtime Shadow Distance": 320, 160, 80, 40;
  - "Realtime Shadow Cascades": 4, 2, 1;
  - "Soft Particles": On, Off;
  - "Particle FX Collision Quality": 4, 3, 2, 1;
  - "Max Pixel Lights": 4, 2, 1, 8, 16.

  The Custom defaults are the lowest settings.

`RefreshQuality` calls `QualitySettings.SetQualityLevel(level)`, then forces the cascade splits to (0.0159, 0.173,
0.42) and the two-cascade split to 0.1. H3VR's own (hidden) developer note says the level "primarily effects lighting
quality (how many lights can be active at once, shadow distance, and shadow quality)".

The quality levels in `globalgamemanagers` (texture quality is Full Res on every level):

| Level | Shadows | Resolution | Cascades | Distance | Pixel lights | MSAA | Aniso | Soft particles |
| --- | --- | --- | --- | --- | --- | --- | --- | --- |
| Ultra | All (hard + soft) | High | 4 | 320 m | 4 | 4x | Force | on |
| High | All | High | 2 | 160 m | 4 | 2x | Force | on |
| Medium | All | Medium | 1 | 80 m | 4 | 2x | Force | off |
| Low | off | Low | 1 | 0 | 4 | off | Enable | off |
| Potato | off | Low | 1 | 0 | 1 | off | off | off |
| Turbo Potato | off | Low | 1 | 0 | 1 | off | off | off (LOD bias 0.7) |

### The three settings (src\Graphics.cs)

| Row | Options (order) | Default | What each option means (H3VR's values) |
| --- | --- | --- | --- |
| Shadow Quality | Ultra, High, Medium, Low, Potato, Turbo Potato | High (Medium from 4.3) | H3VR's "Select Level" for these levels' shadows (table above): Ultra 4 cascades / 320 m / High (2048 map), High 2 / 160 m / High (2048), Medium 1 / 80 m / Medium (1024), Low, Potato, Turbo Potato: no realtime shadows. Custom is left out: it is H3VR's way to set the shadow values one by one, and these levels follow the named levels |
| Texture Quality | Full Res, Half Res, Quarter Res, Eighth Res | Full Res | Unity's texture quality (masterTextureLimit) names. H3VR has no row for it and uses Full Res on every level |
| Ambient Occlusion | Off, On | Off (the user's wish; also H3VR's default) | H3VR's "SSAO (CRAZY EXPENSIVE)": PPv2 MSVO with the values above |

Behavior:
- Config: section "Friendly 45 Settings" (`ShadowQuality`, `TextureQuality`, `AmbientOcclusion`) in the mod's BepInEx
  config. It is saved on every change.
- The settings apply when the level is built (`F45Graphics.Apply` after the build). A change made inside the level
  applies at once, through `SettingChanged`.
- Texture Quality leaves out the top 0-3 mip levels of the mod's own textures:
  - `Assets.Texture(..., skip)` uploads from the chosen mip. A block-compressed level keeps sides that are multiples
    of 4, and at least one further mip is kept.
  - A change inside the level re-reads each texture from the cache folder (`LevelBuilder.RebuildTextures`). Every
    material the level made is pointed at the new texture, and the old one is destroyed.
  - The game's own textures, `QualitySettings.globalTextureMipmapLimit`, and the URP asset are not touched.
    `TextureMipmapLimitGroups` has no runtime `CreateGroup` in this player, so a group was not an option.
  - So leaving the level needs no restore, and the self-test checks that the game's values are the same before and
    after.

**The page (`F45SettingsPage`).**
- RETUBED's `ConfiguR` raises `PortPagesRequested` after its own tabs and rows exist, and the Recomp pages use the same
  hook. The mod subscribes by reflection.
- It adds the tab with `PortAddPage("friendly45", "Friendly 45")`. Its rows use ConfiguR's own prefabs through
  `PortAddRow`:
  - Shadow Quality and Texture Quality are `FreeVendOSSlider` rows in whole steps, whose value read-out shows the
    option name (RETUBED's StepRow pattern);
  - Ambient Occlusion is a `VendOSToggle` (Off/On).
- `F45TabOrder` keeps the tab after every tab whose key starts with "recomp", whatever order the hooks ran in. It
  re-checks twice a second, because the PSVR2 tab can be added later.
- Without the hook (another RETUBED build), there is no page. Any exception is logged and leaves the menu unchanged.
- Without the shader bundle, Shadow Quality and Ambient Occlusion are dimmed and not interactable. This is RETUBED's
  own inapplicable-row look: CanvasGroup with alpha 0.35.

### Fog
The mod already applies H3VR's own RenderSettings fog from the cache: day ExponentialSquared 0.0003 with H3VR's color,
through a `FogVolume` (Custom), because `FogManager` rewrites RenderSettings every frame. Night has none. Both match
H3VR 1:1. Footlong Standard ships only `FOG_EXP2` variants, which is exactly H3VR's mode. H3VR has no other fog: PPv2's
fog is deferred-only, and no fog component exists. The Hub's fog is restored on exit, as before.
Self-test: "fog equals H3VR's" (mode, density, and color within 0.002, or off at night) and a `far_hills` picture
(600 m down the range).

### What H3VR2's renderer can do (evidence)

Two scanners were run (offline analysis scripts, kept outside the repository):
- `shvar.py` lists each shader's passes and per-pass variant keyword sets, from the `m_PlayerSubPrograms` keyword
  indices.
- `player_shaders.py` lists every shader in `RETUBED_Data` (globalgamemanagers.assets, resources.assets,
  sharedassets0, unity_builtin_extra).

What they found:
- **No ShadowCaster pass anywhere.**
  - `footlong.base`'s 66 shaders (Footlong Standard, URP Lit/Unlit/Particles, all Shader Graphs) have only Forward and
    DepthOnly passes.
  - The player's own shaders are URP's internal post and blit shaders, three terrain-detail shaders (Forward,
    DepthOnly, DepthNormals), and built-in extras whose `Legacy Shaders/VertexLit` and `Legacy Shaders/Diffuse` lost
    their shadow passes.
- **No receiver.** Footlong Standard's forward pass has 880 player variants. None has `_MAIN_LIGHT_SHADOWS*` or
  `_SHADOWS_SOFT*`, and `_SCREEN_SPACE_OCCLUSION` is not even among its 66 keywords. The URP asset has main-light
  shadows off, and the renderer (Forward+, native render pass) has one feature, `OnTilePostProcessFeature`.
- **URP's SSAO and screen-space-shadow shaders are not in the build.** Neither "Hidden/Universal Render
  Pipeline/ScreenSpaceAmbientOcclusion" nor "Hidden/Universal Render Pipeline/ScreenSpaceShadows" exists. The
  built-in `Hidden/Internal-ScreenSpaceShadows` exists in `unity_builtin_extra`. It is the built-in pipeline's
  collector, which relies on that pipeline's own shadow-map setup and stereo layout. It is not usable from URP without
  a working matching setup, and that cannot be tested here.
- **Lightmaps exist**, but they cannot carry sun shadows:
  - `LIGHTMAP_ON` (and `DIRLIGHTMAP_COMBINED`) variants ship for every material class the mod uses (`_NORMALMAP`,
    `_ALPHATEST_ON _NORMALMAP`, `_EMISSION ...`).
  - Neither `LIGHTMAP_SHADOW_MIXING`, `SHADOWS_SHADOWMASK`, nor `_MIXED_LIGHTING_SUBTRACTIVE` ships. So a realtime sun
    is always added in full on top of a lightmap, and a lightmap cannot take the sun away where it is shadowed.
  - Marking the sun as baked would take it off every dynamic object: guns, hands, Sosigs, props.
  - Light layers are off and not shipped, so the sun cannot be kept for dynamic objects only.
- **Custom lightmap.** `_USECUSTOMLIGHTMAP` (`_CustomLightmap` on UV1 x `_CustomLightmapColor`) ships, with
  `_BASEALPHAMODE_PBRMAP _NORMALMAP`, on the Hub's and loot containers' materials. What the graph does with it
  (indirect only, albedo multiply, or emission) could not be read: the programs are in the compressed blob. It has no
  `_ALPHATEST_ON` combination, so the ground's alpha-tested blend layers could not use it anyway.

Options considered for shadows, ranked:

| Rank | Option | Possible? | Why |
| --- | --- | --- | --- |
| 1 | Real-time sun shadows, mod shader bundle: casters drawn by the plugin into its own cascaded shadow map with `Hidden/Friendly45/ShadowCaster`, then a screen-space resolve after the opaques with `Hidden/Friendly45/ShadowResolve` | yes, with the editor | This is the only way to get H3VR's real-time behavior: moving props, Sosigs, and the player's guns cast shadows. It also maps H3VR's settings exactly (map size, cascades, distance, splits, soft 3x3 PCF, bias 0.05/0.02, strength 1). Needs the camera depth texture (`UniversalAdditionalCameraData.requiresDepthTexture` in the level; `CopyDepth` ships). The resolve multiplies the opaque image by (A + S N.L vis)/(A + S N.L), so shadowed surfaces keep exactly their ambient term. It differs from H3VR in two ways: the sun's specular in shadow is scaled by the same factor rather than removed, and normals come from depth derivatives (edges of thin geometry may show a 1-pixel seam) |
| 2 | URP's own main-light shadows switched on at runtime (asset fields by reflection) | no | No caster pass and no receiver variant ship. Enabling them would only spend GPU and set keywords with no matching variant |
| 3 | Baked sun visibility for the static level (extractor: rasterize the level from the sun, a light-space depth map with leaf alpha), applied with Unity lightmaps or `_USECUSTOMLIGHTMAP` | no / unknown | Lightmaps cannot remove the realtime sun (see above). The custom lightmap's formula is unknown, and it has no alpha-test variant |
| 4 | Baked sun visibility drawn as a second, multiply-blended layer (`Legacy Shaders/Particles/Multiply` from `footlong.base`) over the ground with planar UVs | possible, without the editor | Static shadows from static casters only, a second draw of 1.5 M triangles, and a factor texture added to the cache (re-extract). It does not follow H3VR's quality levels (no distance, cascades, or map size). Kept as the fallback if the bundle route is refused |
| 5 | Blob shadows (`FX/MobileBlobShadow` ships) | possible | Not H3VR's look. Rejected |

SSAO:
- URP's SSAO shader is not in the build, and Footlong Standard has no SSAO keyword.
- H3VR's effect is PPv2 MSVO (compute shaders plus a composite), applied "ambient only". In Forward, PPv2 runs it as
  an after-opaque multiply.
- The 1:1 route is the same shader bundle, holding PPv2's own MSVO shaders: `MultiScaleVODownsample1/2.compute`,
  `MultiScaleVORender.compute`, `MultiScaleVOUpsample.compute`, and the composite. Take them from the
  `com.unity.postprocessing` 2.x package (Unity Companion License).
- They would be driven by a port of PPv2's `MultiScaleVO.cs` with H3VR's values: quality Medium, intensity 0.5,
  thickness 2, noise filter 0, blur -4.6, upsample -12, color black. Composite: multiply after the opaques.

Night spot light:
- None of these mechanisms lights a surface with a local light. Additional lights are in Footlong Standard's variants
  (`_CLUSTER_LIGHT_LOOP`), yet measured dead in 1.3.
- A resolve-style pass could add a light, but the bundle's resolve pass is a multiply, and adding light needs albedo,
  which is not available after the opaque pass.
- So the moon approximation stays.

### What the lead builds (the shader bundle), and what is still to write
**Superseded by Revision 3.1** (own shader project, batch-mode build, own AO instead of PPv2's MSVO: Unity's MSVO source
may not be shipped in the mod). `notes\shaders\` holds the 3.0 drafts, never built and no longer used: the shaders are
in `shaders_project\Assets\Friendly45\Shaders`. Kept for the record:

Sources:
- `notes\shaders\F45ShadowCaster.shader`, `F45ShadowResolve.shader`, and `BuildF45Shaders.cs` (editor menu
  Tools > Friendly 45 > Build shader bundle);
- for SSAO, PPv2's MSVO shaders from the `com.unity.postprocessing` 2.x package.

Steps:
1. Open `port\unity_test_kit` in Unity 6000.3.3f1. It has RETUBED's URP; Vulkan must be in the Windows graphics APIs.
2. Copy the two .shader files to `Assets/Friendly45Shaders`. For SSAO, copy PPv2's `MultiScaleVO*.compute` and the
   MSVO composite shader there too.
3. Copy `BuildF45Shaders.cs` to `Assets/Editor`, then run the menu item.
4. Copy `Friendly45Bundle/friendly45_shaders.bundle` next to `Friendly45Range.dll`.
   - With the bundle present, the page enables the two rows.
   - The bundle holds no H3VR content.

**Not yet written (plugin side):** the runtime passes that use the bundle. This work should start once the lead agrees
to the bundle route. The design:
- Load the bundle when the level is built; release it on exit.
- Draw the cascaded shadow map: an atlas of `MapSize`, cascades and splits as in the table, a stable-fit orthographic
  sphere per cascade. Casters are every renderer of the level, its props, the Vendo, and the game's items and Sosigs
  (`CommandBuffer.DrawRenderer` with the caster material; per-renderer `_BaseMap`/`_Cutoff` for cut-out materials).
- Run the resolve pass and the MSVO passes from `RenderPipelineManager.beginCameraRendering` with
  `ScriptableRenderer.EnqueuePass` (RenderGraph `RecordRenderGraph`), at `AfterRenderingOpaques`.
- Set `requiresDepthTexture` on the head camera while the level is up.
- Self-test: shadows off/Ultra picture pair, and a reading in a tree's shadow against one in the open; AO off/on pair.

### Lighting values compared with H3VR (not changed in 3.0)
- **What already matches.** The sun, the day trilight, both skies, the reflections, and the night ambient are H3VR's
  own values (Revisions 1.0-1.3).
- **What differs.** H3VR's camera grading is not reproduced: ACES with +1 EV post-exposure, contrast -15, saturation
  +3, temperature 9.5, and bloom (intensity 1, threshold 1). H3VR2 applies its own game-wide grading instead (GT
  tonemapper: linear start 0.22, black tightness 1.33), so H3VR's thumbnails look brighter and warmer.
- **The next lever, not built.** A global URP Volume in the level at a priority above the game's, with H3VR's
  ColorAdjustments, WhiteBalance, Tonemapping ACES, and Bloom values.
  - Unverified: whether the ACES LUT-builder keyword ships. `LutBuilderHdr` is in the build; its variants were not
    listed.
  - Unverified: whether RETUBED's on-tile post honors volume overrides.
  - Checking both needs a run.

### Self-test (`src\AutotestSettings.cs`, stage "settings and fog checks", 120 s)
- "fog equals H3VR's", plus the picture `far_hills`.
- "settings carry H3VR's option names and order" (with the defaults).
- "Friendly 45 page after the Recomp pages, with its three rows". This runs when a Configure app has already been
  opened: ConfiguR builds its pages on first open. Otherwise it is logged and the rows' setters are used.
- "settings change through the page, apply in the level, and persist". It sets Ultra, Half Res, and On through the
  rows' widgets, reloads the config from disk, and requires that the level's textures now skip one mip (a 256+
  texture's width halves).
- "the game's own graphics state untouched in the level". It compares QualitySettings (mip limit, shadows, distance,
  cascades), the URP asset (main-light shadows, distance, cascades), and the renderer feature count.
- "settings put back".
- After the return to the Hub: "the game's quality and URP settings as before the level".
- Shadows and SSAO pictures and measurements wait for the bundle.

**Only the headset can confirm:** the page's look and touch (step rows, dimmed rows), and the texture-quality change
inside the level (about a second of re-uploading, no stall).

## Revision 3.1 (plugin 3.1.0; extractor 2.8.0 and cache format 7 unchanged: no re-extract)

Goal (the user's decisions): real-time sun shadows and SSAO through the mod's own shader bundle, matching H3VR's values;
a new "Post Processing" row (H3VR2 or H3VR, default H3VR) that gives the two levels H3VR's color grading and bloom.

Status (first hand-over):
- Written and compiled: the shader project and its batch-mode build method, the runtime passes for shadows and AO
  (`src\Shading.cs`), the post-processing volume (`src\PostFx.cs`), the fourth row, the config, and the self-test stage
  (`src\AutotestShading.cs`). Plugin: 0 errors, 0 warnings. The editor script compiles offline against Unity's own
  editor assemblies (Bee response file of `unity\PortRun`, scratch output only).
- Not yet run: the bundle has never been built (the lead's step), so nothing of the shaders is verified on a GPU.
  Post-processing needs no bundle and runs as soon as the plugin is installed.

### The shader bundle (`shaders_project\`)
- Plain files: `Packages\manifest.json` (URP and core 17.3.0, the versions the game's player is built with; both are
  built into the 6000.3.3f1 editor, so nothing is downloaded), `ProjectSettings\ProjectVersion.txt` (6000.3.3f1), and
  `Assets\`. Unity creates every other project file on first open. No URP asset is assigned: the shaders only include
  URP's shader library, which needs none.
- Shaders (`Assets\Friendly45\Shaders`), all written for this mod:
  - `F45ShadowCaster.shader` (`Hidden/Friendly45/ShadowCaster`): the caster, used as an override shader.
  - `F45Resolve.shader` (`Hidden/Friendly45/Resolve`): shadows and AO onto the lit image. Keywords
    (`multi_compile_local`, so every combination is always in the bundle): `F45_CASCADES2`/`F45_CASCADES4`,
    `F45_NOSHADOWS` (AO only), `F45_AO`.
  - `F45AmbientOcclusion.shader` (`Hidden/Friendly45/AmbientOcclusion`): AO compute and blur passes.
  - `F45Common.hlsl`: position reconstruction shared by the full-screen shaders.
  - URP files relied on at build time only (by `#include`; only compiled code lands in the bundle):
    `Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl` (and what it includes from core: the
    platform macros, `TransformObjectToWorld`, `LOAD_TEXTURE2D`, `SAMPLE_TEXTURE2D_SHADOW`).
- No compute shaders: everything is fragment work, so Vulkan compute-kernel support does not matter.
- Build: `Assets\Editor\F45BundleBuilder.cs`, method `Friendly45.EditorTools.F45BundleBuilder.Build`. It sets
  StandaloneWindows64 with Vulkan first and Direct3D 11 second, linear color space; compiles every pass of every shader
  for Vulkan and D3D11 with every keyword set the plugin uses (`ShaderData.Pass.CompileVariant`), collecting every
  message (`ShaderUtil.GetShaderMessages` plus each variant's own); builds the AssetBundle (chunk compression, strict
  mode); copies it to `build\friendly45_shaders.bundle`; writes `build\friendly45_shaders_report.txt` (shaders,
  passes, keywords, messages per shader and variant, size, SHA-256, Unity hash, and the bundle's contents as loaded);
  and exits 1 on any compile error.
- Command (the lead runs it; Unity must not be open on that project):

      "<Unity 6000.3.3f1>\Editor\Unity.exe" -batchmode -nographics -quit -buildTarget Win64
          -projectPath "<MOD>\shaders_project" -executeMethod Friendly45.EditorTools.F45BundleBuilder.Build
          -logFile "<MOD>\shaders_project\BundleBuild\unity_build.log"

- The plugin loads the bundle once per session (`F45Shading.Load`) and logs one line, `shader bundle: ...`: absent,
  did not load (other Unity version or damaged), a shader missing, a shader with `isSupported` false, no shadow-map
  format, or a graphics API other than Vulkan/D3D11. Shadow Quality is usable only when the caster and resolve
  shaders are supported, Ambient Occlusion only when the resolve and AO shaders are; otherwise the row stays dimmed
  and nothing is drawn (today's behavior).

### Why RenderGraph, and how the pass gets in
- The game's URP global settings have RenderGraph compatibility mode off (`m_EnableRenderCompatibilityMode: 0` in
  the RETUBED project's `UniversalRenderPipelineGlobalSettings.asset`; in 6000.3 compatibility mode is gone unless a
  scripting define brings it back). So the pass implements `RecordRenderGraph`; `Execute` is never called.
- It is added per camera from `RenderPipelineManager.beginCameraRendering` with `ScriptableRenderer.EnqueuePass`, not
  as a renderer feature: no asset or renderer data is touched, and removing the callback removes it. URP calls
  `beginCameraRendering` once per XR pass, so in multi-pass stereo each eye records its own pass.
- Cameras: base cameras of type Game or VR, perspective, whose culling mask includes the level's layer 3. That is the
  headset camera, RETUBED's desktop spectator, scope cameras, and the self-test's picture camera; UI and overlay
  cameras are left alone.

### Shadows: casting
- The cascade fit follows Unity 5.6's "stable fit": per cascade the smallest sphere around the view-frustum slice
  (the camera's widest extent, both eyes when stereo), its center snapped to whole shadow-map texels in light space,
  so the shadows do not shimmer when the head moves or turns. Splits are H3VR's (GM.RefreshQuality): 4 cascades at
  0.0159 / 0.173 / 0.42 of the distance (320 m: 5.1, 55.4, 134.4, 320 m), 2 cascades at 0.1 (160 m: 16, 160 m), 1
  cascade to 80 m.
- Map sizes: Unity 5.x sizes a directional light's map from the screen (next power of two of about twice the larger
  side for "High") and caps it per quality level (Low 512, Medium 1024, High 2048, Very High 4096). At any VR eye
  resolution the cap applies, so H3VR's "High" is 2048 and "Medium" 1024. The atlas is laid out as URP does: one
  cascade uses the whole map, two use two 1024 tiles side by side (2048 x 1024), four use four 1024 tiles (2048 x
  2048). Each tile keeps a two-texel margin so the soft filter never reads a neighbor.
- Casters: per cascade, `ScriptableRenderContext.Cull` with the camera's own culling parameters, but the five planes
  of the cascade's light-space box (left, right, bottom, top, far; open toward the sun, so casters above the box are
  kept) and no occlusion culling. LOD selection stays the camera's. Culling mask: the camera's, without the UI layer.
  The renderer list draws every opaque renderer (queues 0-2500) with a `DepthOnly` pass (all of the game's opaque
  shaders and the mod's materials have one) with `DrawingSettings.overrideShader` = the caster: Unity keeps each
  renderer's own material properties, so cut-out leaves and the ground's alpha-tested layers clip with their own
  `_BaseMap`, `_BaseColor.a`, and `_Cutoff` (only where `_AlphaClip` is 1, as Footlong Standard sets it). Skinned meshes
  (Sosigs, hands), props, items, held guns, and the Vendo cast like the level. The caster ignores each renderer's
  "cast shadows" flag on purpose: the game sets it off everywhere (it never had shadows).
- Casters in front of a cascade's near plane are flattened onto it in the vertex shader, so the box needs no extra
  depth toward the sun.
- Bias: Unity 5.6's built-in pipeline scales a light's bias values by the cascade's texel size inside the engine
  (closed source, not readable). The mod applies the same kind of bias in world units per cascade: the caster moves
  away from the sun by `ShadowDepthBiasTexels` (2.5) texels and inward along its normal by `ShadowNormalBiasTexels`
  (1.5) texels times the sine of the normal-to-sun angle (the form of Unity's own normal bias). These defaults are the
  "acne-free with a 5-texel filter" equivalent of H3VR's 0.05 / 0.02 (URP's own defaults with soft shadows come to
  2.5 / 2.5); the self-test checks open sunlit ground for acne, and both are in the config's Debug section. World
  sizes at High: cascade texel about 5 cm (0-16 m), so the depth bias is about 13 cm there; at Ultra about 1.7 cm in
  the first 5 m.
- Soft shadows: 9 bilinear depth-compare taps one texel apart, weights 1-2-1 per axis: a filter about five texels wide
  with a tent-like falloff, comparable to Unity 5.6's soft shadows (a 5 x 5 tent PCF on desktop). Strength 1 (H3VR's
  sun). Shadows fade out from 0.9 to 1.0 of the shadow distance, as Unity's built-in shadows do.
- The map is drawn once per frame, by the first camera; the second eye and any camera within 25 cm and 6 degrees of
  it in the same frame reuse it. A camera elsewhere (the self-test's picture camera) gets its own fit.

### Shadows: receiving (the resolve)
- After the opaques and the sky (`AfterRenderingSkybox`; URP copies the depth texture right before, because the pass
  asks for depth with `ConfigureInput(Depth)`), one full-screen triangle multiplies the color target (`Blend DstColor
  Zero`) by
      f = (A * ao + S * vis) / (A + S),   per channel, A = ambient(n), S = sunColor x saturate(n . l)
  A is the level's ambient along the normal: Unity's own evaluation of `RenderSettings.ambientProbe` (the same SH the
  mod writes into the light probes), fitted by least squares into the 9 terms of a quadratic polynomial of the normal,
  which is exact for an L2 probe and needs no SH convention. S is the light's linear color x intensity, as URP
  computes it.
- Exactness and error: a Lambert surface lit as albedo x (A + S) becomes albedo x (A x ao + S x vis): a shadowed
  surface keeps exactly its ambient. The error elsewhere:
  - sun specular in shadow is scaled by f instead of removed (an overestimate of `spec x f`; f is about 0.2 for the
    day ground, so 20 % of a highlight stays);
  - environment reflections in shadow are scaled by f instead of kept (shiny metal in shadow is too dark by
    `refl x (1 - f)`);
  - normal-mapped detail: f uses the depth-buffer normal, so in shadow the sun's normal-map shading is not fully
    removed (relative error `S (n_map - n_geo) . l / (A + S n_geo . l)`, small for H3VR's flat ground maps);
  - material occlusion (`_PbrMap` G) also scales the ambient term, which the formula does not know: shadowed areas
    with strong material AO come out slightly brighter than true;
  - emissive surfaces in shadow are darkened (should not be; the clay thrower's lights only);
  - fog: where the fog hides a surface the factor is faded to 1 (`exp(-(density x distance)^2)`, H3VR's exp2 fog;
    0.99 at 320 m, so it never matters in the day level).
- Normals come from the depth buffer: per axis the neighbor whose depth is closer to the center pixel's is used, so
  object edges do not bend them; a one-pixel seam can remain on very thin geometry.
- Positions: the plugin passes, per eye, world-space ray vectors built from that eye's own view and projection
  matrices (`UniversalCameraData.GetViewMatrix/GetProjectionMatrix`) and the near/far terms for linear depth; the
  shader works in the target's pixel grid (`SV_POSITION` and `LOAD`). No URP camera globals are used, so the pass
  does not depend on what is bound at that point of the frame. Image orientation: the depth and color targets are
  stored bottom-up when they are render textures (Unity flips the projection), top-down when the pass draws straight
  into a back buffer on Vulkan or D3D: the plugin passes the sign (`resourceData.isActiveTargetBackBuffer`).
- MSAA (the game's 2x): the depth texture is URP's resolved copy (CopyDepth ships its `_DEPTH_MSAA_2` variants); the
  multiply is drawn into the MSAA color target, all samples alike. Render scale: sizes come from the camera's target
  descriptor, which carries it. Stereo: multi-pass works per eye (above); single-pass instanced is detected
  (`XRSettings.stereoRenderingMode`) and logged as unsupported, and nothing is drawn then (the headset uses
  multi-pass per the player logs).
- Transparent objects and particles neither receive the shadow nor are darkened by AO: they are drawn after the pass
  (the same as H3VR's own screen-space shadow collector did not apply to transparents).

### Night
H3VR's night casts shadows only from its small spot light, which lights nothing here (Revision 1.3); the moon is the
mod's approximation. A moon shadow would be a look H3VR never had, so it is off: `Lighting.NightMoonShadows` (default
false) lets the moon cast with the Shadow Quality values. Ambient occlusion works at night when it is on.

### Ambient occlusion (own, in the spirit of H3VR's MSVO)
- Not ported: PPv2's MSVO compute shaders are Unity Companion License code; the mod ships only its own.
- Method: volumetric obscurance. Around each visible point a sphere of radius R is tested against the depth buffer,
  read as a solid of thickness T behind each visible surface; the occupied fraction O of the sphere's volume is 1/2 on
  open flat ground, so visibility = saturate(2 - 2 O): 1 in the open, 1/2 in a right-angled crevice. No normals are
  needed (a plane halves any sphere centered on it), so flat ground never darkens.
- H3VR's values mapped: two scales combined as a product (MSVO combines its levels multiplicatively), R = 0.25 m
  (H3VR's radius) and 1 m; 8 samples each (H3VR's quality Medium); T = thickness x R (H3VR's thickness modifier 2);
  factor 1 - intensity x (1 - visibility) with H3VR's intensity 0.5; color black. "Ambient only": since round 2 the
  factor multiplies the whole opaque color, because PPv2 honors "ambient only" only in deferred rendering and H3VR
  renders forward (see "Round 2"). H3VR's noise filter, blur, and upsample tolerances belong to MSVO's own pipeline and
  have no counterpart; the blur here is depth-aware with a fixed tolerance.
- Cost: half resolution (RG16F: visibility and eye depth), two blur passes, and a depth-aware upsample in the resolve.
- Differs from H3VR: MSVO's radius grows with distance in screen space (its levels are 1/2 to 1/16 resolution); this
  one is in world space (radii capped at 8 % of the image height), so distant hills get less large-scale darkening.

### Post-processing (`src\PostFx.cs`; no bundle)
How H3VR2 does it on PC: URP's standard post path on the headset camera (renderPostProcessing on, volume mask layer
30), LDR color grading (the asset's grading mode), and the game's Gran Turismo tonemapper from URP's default volume
profile (mode GT, a modified URP). RETUBED's spectator copies the head camera's post and mask (plus its own
spectator-only layer). The player ships `UberPost` with `_TONEMAP_ACES`, `_TONEMAP_GT`, `_TONEMAP_NEUTRAL`,
`_BLOOM_LQ`, and `_BLOOM_HQ` in every combination (read from `globalgamemanagers.assets`), plus `LutBuilderLdr` and
the `Bloom` passes, so H3VR's grading needs no shader of the mod's own. Footlong Standard has no tonemapping keyword
(none in the material keyword scans `notes\analysis\h2_material_keywords.json` and `h2_fs_keywords.log`), and the
GT tonemapper is the post pass's (`_TONEMAP_GT`), so overriding the volume's mode replaces it rather than stacking.
In LDR grading URP tonemaps in the uber pass and grades in the LDR LUT after it.

"H3VR" = one global Volume on the camera's volume layer, priority 9 (above the default profile; below the game's
pause-menu desaturation at 10 and its view fade at 100, so both keep working), destroyed on leaving the level. It
overrides only what H3VR's profiles set. H3VR's full profile values, read from the install (scenepp.py, ppread.py):

| H3VR (PPv2 2.x) | Value | URP override | Mapping |
| --- | --- | --- | --- |
| ColorGrading mode | High Definition Range | (the asset's LDR grading) | see "order" below |
| tonemapper | ACES (toe/shoulder curve unused) | Tonemapping.mode ACES | same ACES RRT + ODT reference fit in both; replaces GT, so never two tonemappers |
| postExposure | 1.0 EV | ColorAdjustments.postExposure 1 | identical: x 2^EV before tonemapping |
| contrast | -15 | ColorAdjustments.contrast -15 | same scale (-100..100, factor 1 + c / 100 around ACEScc mid gray) |
| saturation | 3 | ColorAdjustments.saturation 3 | same scale (factor 1 + s / 100) |
| temperature, tint | 9.5, 0 | WhiteBalance 9.5, 0 | same scale and LMS formula |
| hueShift, brightness, colorFilter | 0, 0, white | not overridden | the defaults |
| channel mixer | identity (R row not overridden) | not overridden | identity |
| lift / gamma / gain | defaults, not overridden | not overridden | neutral |
| master / R / G / B curves | identity (two keys 0,0 -> 1,1) | not overridden | identity |
| hue-vs-hue/sat, sat-vs-sat, lum-vs-sat | not overridden, empty | not overridden | neutral |
| external / log / LDR LUT | none | not overridden | none |
| Bloom intensity | 1 | Bloom.intensity = levels x (2^(1/10) - 1) | PPv2 adds (2^(i/10) - 1) x the sum of all its levels; URP adds intensity x a weighted mean of its levels, so equal energy for a large bright area needs the level count as factor (6 levels at a 2,000-pixel eye: 0.43) |
| threshold | 1 | Bloom.threshold 1 | both treat it as a gamma-space value turned linear (1 -> 1) |
| soft knee | 0.5 | (URP's knee is fixed at 0.5 x threshold) | identical |
| diffusion | 7 | Bloom.maxIterations = floor(log2(max eye side / 2) + 7 - 10); scatter 0.83 | PPv2 picks its level count from diffusion; URP's weights (1 - s), s (1 - s), ... with s = lerp(0.05, 0.95, 0.83) = 0.80 spread over all levels |
| anamorphic ratio | 0 | none | URP bloom is round |
| color | white | Bloom.tint white | same |
| mobile optimized | true | highQualityFiltering false (`_BLOOM_LQ`) | the fast filter |
| dirt texture, intensity | none, 0 | dirtIntensity 0 | none |
| AmbientOcclusion | MSVO, Medium, 0.5, radius 0.25, thickness 2, ambient only, black, noise 0, blur -4.6, upsample -12 | (the bundle's AO) | above |

Order, and what the result is relative to H3VR's image: PPv2 in HDR mode applies white balance, contrast, and
saturation to the scene values before the ACES tonemapper; URP in the game's LDR mode applies them after it, to the
display values. Exposure, ACES, bloom (added before exposure in both), and the bloom threshold are in the same place,
so the brightness and contrast curve match; the three small grading values act after the curve instead of before. The
size of that difference has not been measured yet (next round: an offline simulation of both pipelines over the
level's color range, and fitted URP values if the difference is visible). "H3VR2" = no volume: today's picture.

### Settings (`src\Graphics.cs`)
- New row "Post Processing" (a toggle labeled H3VR2 / H3VR, default H3VR, after Ambient Occlusion), config
  `Friendly 45 Settings / PostProcessing` (H3VR2 or H3VR). Applies at once in the level and only there.
- Shadow Quality and Ambient Occlusion are usable when the bundle is loaded and its shaders are supported (each on its
  own), dimmed otherwise.
- New config: `Lighting / NightMoonShadows` (false), `Debug / ShadowDepthBiasTexels` (2.5), `Debug /
  ShadowNormalBiasTexels` (1.5).
- Restore on leaving (`LevelBuilder.ReleaseGraphics`, on BeforeSceneExit and on the builder's destruction): the camera
  callback removed, the shadow map released, the materials destroyed, the volume and its profile destroyed. The game's
  URP asset, renderer data, cameras, and QualitySettings are never written.

### Self-test (stage "shadows, AO, and post-processing", 300 s, after the settings checks)
- Post Processing: pictures `post_h3vr2` and `post_h3vr` from the firing point; check that the volume exists only in
  H3VR mode and the pictures differ; the camera's volume stack is logged (tonemapper, exposure, contrast, saturation,
  temperature, bloom values); mean brightness, saturation, and white point (99th percentile) of both pictures are
  logged against the same statistics of `cache\thumb_day.png` / `thumb_night.png` (a sanity measure, not judged).
- "shader bundle loaded and its shaders supported".
- Frame time per setting (Low, Medium, High, Ultra, High + AO, Low + AO; 2 s each after 30 frames).
- Shadows (day; at night only with NightMoonShadows): a ground point whose sun ray hits a level object within 12 m
  (a target frame or prop; and separately a tree), and an open point 0.8-2.5 m from it with a clear sun ray. Pictures
  `shadow_<frames|trees>_<low|high|ultra>` with readings at both points. Pass: shadow/open at High and Ultra under 0.8
  x its value at Off; open ground at High within 0.93-1.07 of Off (no acne). Expected: about 0.4-0.6 at High (the
  ground keeps its ambient, a fifth of its sunlit value in linear terms, about half after the tonemapper and sRGB).
- Stereo sanity: the frames pair from two eye positions 64 mm apart (`shadow_frames_eyeL/R`); the shadow must stay on
  the same world point in both.
- Moving shadow: a 1 m test cube with a level material, 1.6 m up along the sun ray over open ground, then moved 3 m:
  the darker of the two ground spots must follow it (`moving_shadow_1/2`).
- AO: the same cube resting on open ground, shadows off: the ground 4 cm from its face must darken (On/Off under 0.97)
  and open ground 2.5 m away must not (0.97-1.03) (`ao_off`, `ao_on`).
- "shading drew without errors" (counters and the last error), "no shader, RenderGraph, render-pass, or null-reference
  errors while drawing" (log lines of this stage), "graphics settings put back".
- After the return to the Hub: "Friendly 45 shadows, AO, and post-processing gone in the Hub", next to the existing
  "the game's quality and URP settings as before the level".

### Performance (estimate; the self-test measures the desktop frame time)
Per frame at High: 2 culls (CPU, about 0.1-0.3 ms) and two 1024 cascades of the culled level (about 0.2-0.4 ms GPU);
per eye a depth copy (0.1 ms) and the resolve (5 depth loads and 9 shadow taps per pixel, about 0.3-0.5 ms at a
2,000 x 2,200 eye). Ultra: four cascades (about +0.3 ms). AO: about 0.4-0.8 ms per eye at half resolution. No
per-frame managed allocations (static lambdas, preallocated arrays and property blocks).

### Only the headset can confirm
Multi-pass per-eye correctness in the real XR targets (the desktop pictures cover two eye positions, not the XR
render path), the shadow's stability when the head moves (texel snapping), the cost on the player's GPU at the eye
resolution, and the page's new row.

### Round 2 (after the first build and self-test runs; plugin still 3.1.0)
Round 1 results: the bundle built with 0 errors; in the game the caster was "not supported", AO had almost no visible
effect (day 0.990 at the crevice and on open ground alike, night 1.000), and Post Processing H3VR looked washed out
(day saturation 0.289 -> 0.224, night mean 8.1 -> 19.8 and saturation 0.540 -> 0.214). Post Processing passed its own
check; everything was removed in the Hub; no errors in the logs.

**Caster: stripped at build time.** The build log shows "After scriptable stripping: 0" for the caster's pass on both
APIs (the resolve and AO kept all 12 and 1). The cause: the pass had a custom `LightMode` tag, which makes it an "SRP
pass"; with no pipeline asset in the build project, Shader Graph's built-in-pipeline stripper
(`com.unity.shadergraph/Editor/Generation/Targets/BuiltIn/Editor/ShaderPreprocessor.cs`, `StripUnusedPass`) removes
every variant of SRP passes, for every shader. The bundle then held a caster with no programs (Unity reported the
error shader's 3 passes for it). Fix: no `LightMode` tag (the plugin picks the pass by index). The builder now has an
`IPreprocessShaders` watcher with the last callback order that counts the variants each of the mod's passes keeps
after every stripper; the report lists them ("variants kept in the bundle"), and a pass with fewer than its keyword
sets x 2 APIs fails the build (exit 1, bundle not copied).

**AO: applied to the ambient term only, which is about a quarter of a sunlit pixel.** The difference image of
`ao_off`/`ao_on` shows the effect working (halos at the box's base, under the table, around the log), but scaled by
A / (A + S), about 0.23 in the sun. H3VR renders forward, and PPv2 honors "ambient only" only in deferred rendering
with HDR; in forward it composites MSVO after the opaques as a multiply on the whole color. So since round 2 the
resolve computes `f = ao x (A + S x vis) / (A + S)`. The self-test check now reads five points along the box's base
and six open points 2.5-3.5 m away and judges the medians (crevice under 0.95, open ground 0.97-1.03): round 1's single
open point sat next to a plant.

**Post-processing: measured offline** (offline analysis scripts `postsim.py`, `exactsim.py`, kept outside the repository).
The H3VR2 picture is turned back into scene values by inverting sRGB and the game's GT curve (its exact parameters
from the URP patch), then pushed through models of both paths (ACES by Hill's RRT + ODT fit):
- The model of URP's path without bloom reproduces the real round-1 H3VR picture within 2.6/255 (day): bloom is not
  what washes it out.
- Day: ACES with +1 EV is itself brighter and less saturated than H3VR2's GT on this scene (mean 128 -> about 142-147,
  saturation 0.29 -> 0.23 in either order). That is H3VR's grading, not an error; H3VR's thumbnail is more saturated
  because of what it shows (warm sunlit ground in shadow-rich light, another view).
- Night: URP's LDR contrast (-15, in LogC after the tonemapper) is affine in LogC's toe, so it lifts black to about
  24/255 and drains the color: modeled saturation 0.10 against 0.48 in H3VR's order. This is the night wash-out.
- Taking H3VR's values literally in URP gives a mean error of 21/255 against H3VR's order; values fitted over both
  levels (contrast -2.5, saturation 0, exposure 0.85 EV) still leave 3/255.
- Plain answer for round 1: H3VR mode was not closer to H3VR's thumbnails than H3VR2 mode (day mean -10 vs +10/255,
  saturation -0.02 vs -0.08; night much too bright and gray), and the LDR order caused the night part of it.

**Post-processing: the fix ("exact" mode).** A new bundle shader `Hidden/Friendly45/Grade` runs right before URP's
post-processing (`BeforeRenderingPostProcessing`, blit into a new texture that becomes the camera color) and applies
H3VR's grading as PPv2's HDR mode does: saturation (1.03) and contrast (0.85) in ACEScc around ACEScc mid gray with AP1
luminance weights, then white balance in ACEScg, using the game's own `ColorUtils.ColorBalanceToLMSCoeffs(9.5, 0)` and
the CAT02 LMS matrix of Rec.709. The color-space matrices are computed in the plugin from the primaries and whites
(Rec.709/D65, AP1/ACES white, Bradford adaptation; they reproduce the standard sRGB -> ACEScg matrix to 4 decimals).
URP's volume then sets only ACES, the exposure, and bloom. Contrast in log space turns an exposure e into e^k, so URP's
exposure is 0.85 x 1 EV; the result equals H3VR's order exactly (checked numerically: 3e-14). Bloom: URP now sees the
graded values, so its threshold becomes 0.18 x (1 / 0.18)^0.85 = 0.77 (linear); bloom was measured negligible here.
Uncertain: whether PPv2 applies its white balance in ACEScg (assumed) or before converting to ACES; at +9.5 the two
differ by under 1/255.
Without the grading shader (no bundle) "H3VR" falls back to the fitted URP values above (WhiteBalance +9.5 kept).
Night: the night's ambient (x3) and moon were tuned to H3VR's night pictures through H3VR2's GT curve; H3VR's curve
shows the same dark scene values about 1.35 x brighter (0.74 x the scene value for the same display level), so at night
the exposure is lowered by 0.43 EV in H3VR mode to keep that tuning. The day uses H3VR's own sun and ambient and is not
changed. Predicted for the self-test's view: day mean 142/255, saturation 0.227; night mean 8.0/255, saturation 0.475
(H3VR2 mode: 128 / 0.288 and 8.6 / 0.496).
New check: "Post Processing H3VR keeps H3VR's black level and color (grading in H3VR's order)": the H3VR picture's 1st
percentile at most 6/255 above H3VR2's and its saturation at least 0.7 x H3VR2's (round 1 would fail it at night).

**Round 3 (after round 2's runs: shadows, AO, and the grading pass all load and draw on Vulkan).**
- Build watcher: Unity processes the fragment stage only for D3D11 (Vulkan links both stages into one program), so the
  watcher now expects vertex >= keyword sets x 2 APIs and fragment >= keyword sets. Round 2's "FAILED, 5 errors" was
  this false alarm; nothing had been stripped.
- Bright squiggles inside shadows (grass and gravel): pixels with a High/Off ratio of exactly 1.00, alternating pixel
  by pixel along the edges of the ground's alpha-tested layers. Those layers lie 1.5 mm apart and their dithered
  alpha-to-coverage edges leave 1-pixel slivers; the 1-pixel depth normal of a sliver tilts far enough to face away
  from the sun, and then the resolve treated the pixel as a back face (f = 1, full sun). Fix (`F45Normal`): per axis,
  where the surface is continuous 2 pixels each way (second differences under 2 % of the depth + 5 mm), the central
  difference of the samples 2 pixels away, which leaves out the center pixel; real object edges still use the closer
  1-pixel neighbor. The concrete pad had no squiggles: it has no layers.
- Bright 1-pixel outlines on leaves in shadow: URP's MSAA depth copy keeps the farthest sample of each pixel
  (`CopyDepthPass.hlsl`, reversed Z: `min`), while the color holds the mean of its samples. At a silhouette the depth is
  the background's, so a sunlit background left the leaf's half of the pixel at full sun. Fix: with an MSAA target
  (`_F45Fog.y` = sample count), a pixel whose nearest 4-neighbor is more than 3 % nearer (or which is the sky next to
  geometry) takes the mean of its own factor and that neighbor's.
- Self-test sampling: most of the ground near the range lies under tree canopies, which have no colliders, so the
  "open" points and the moving cube's first spot were in shadow. A point now counts as sunlit only when its sun ray
  is clear of colliders and passes no tree's canopy (a cylinder 4.5 m around each trunk collider, 2-28 m above its
  base); the frames' shadow point must not be under a canopy either; open points are searched up to 6 m away and the
  camera backs off with the distance.
- AO check: the effect works (round 2's darkest crevice points 0.846/0.847; night 0.633); points 1-3 read a plant
  standing at the box's base (184/154/143, lit leaves). Judged now by the mean of the three darkest crevice points
  (under 0.93) and the open-ground median (0.97-1.03). The strength is left at H3VR's intensity 0.5.
- Post black point: round 2 measured 35 vs 25/255 (H3VR vs H3VR2, both pictures with shadows, same view). H3VR's
  curve shows dark values brighter than GT (offline table, gray): H3VR2 level 25 maps to about 32, so the +10 is H3VR's
  tone curve, not a lift (round 1's LDR lift was another +20). The check now carries the H3VR2 picture's black point
  through that table (day, and night with -0.43 EV) and passes within 6/255.
- "ground brightness even across the center/surround boundary" compares the ground's material across the boundary;
  tree shadows fell on one side (east 0.54). Its two pictures are now taken with sun shadows off.
- Night "can mist visible from 7 m" (12.8 -> 15.5): in a dark picture a visible cloud changes the reading by a
  fraction of it; the check also passes with a change of at least 20 % of the reading and at least 2/255.

**Round 4 (round 3: build clean, both artifacts gone; day checks still sampling the wrong places). No shader changed.**
- Run time 143 s -> 334 s: round 3's canopy test (61 ray samples x 44 trees) ran for up to 80 ring candidates of every
  grid point in a tree's shadow, about 160,000 tests. It is gone.
- Sunlit ground is now read from the rendering itself: a probe is a near-vertical picture pair (shadows off, then High)
  over the area, and a point is sunlit when High/Off is 0.95-1.05 there and 30 cm around it (and its sun ray is clear
  of colliders). The shadow point stays geometric (its sun ray hits a frame or a trunk within 12 m), so the shadow the
  check asserts is predicted independently of the rendering; the probe also confirms it (High/Off under 0.85) and up
  to four candidates are tried. The moving cube's two spots and the AO box's spot, readings, and camera spot are chosen
  the same way (up to six candidates each; at night, without sun shadows, the first candidate).
- Two-eye check: asserts what it is about, that both eyes read the same shadow/open ratio (within 6 %).
- AO, day vs night (round 3: day crevice 0.85-1.0, night 0.60): the box was misplaced by day. It stood under a pine
  whose low boughs filled the foreground; crevice points 1-4 read needles (178/156/137/134/255, unchanged), and the
  difference image still shows AO halos on the ground under the boughs. At night the box stood in the open with a clean
  halo along its base and sides. The factor is the same; what differs in the readings is the sRGB encoding: a linear
  factor of 0.6 reads as about 0.6 near black (sRGB's linear segment, the night's 15-25/255) and as about
  0.6^(1/2.4) = 0.81 in the mid-tones (round 2's sunlit crevice: 0.846).
- Mist (day check 43; history FAIL / PASS / FAIL): the cloud is plainly visible in round 3's day pictures. The difference
  of `can_mist_far_before` and `can_mist_far_015` shows it as a 2,213-pixel blob just below the image center, brighter by
  +67/255 on average (peak +177), at the can's own height; the fixed reading points were 0.15-0.5 m above the can and
  read +1. It passed or failed with where the cloud happened to rise. The check now reads the pixels within 0.6 m of the
  can that brighten by 16/255 or more (pass: at least 300 pixels and at least +16/255 on average; round 3: day 5,148
  pixels at +65, night 2,154 at +126), and it runs a second time with a fourth can under the other post-processing mode
  (pictures `*_h3vr2` or `*_h3vr`), so H3VR and H3VR2 can be compared directly.

**Round 5 (round 4: shadow, two-eye, post, and mist checks pass day and night). Test code only; no shader changed.**
- Watchdog at "returning to the Hub" (time scale 0, focused True): not the mod. `f45_day.log` shows two focus losses
  during the shading stage (`[Pause] OnApplicationFocus(False)`, lines 1553 and 1635); the game's `Footlong.Pause`
  pauses itself on focus loss (a count). The second focus loss was still pending when the test paused and pressed
  Return To Hub (count 2 -> 1), and when focus came back the transition had `BlockPauseUnpause` set, so the unpause was
  dropped ("Ignoring request to unpause game"): the game stayed paused at time scale 0 and the Hub load stalled. The mod
  never touches `Pause` or the time scale; the same can happen in the unmodded game when focus returns during a level
  change. The test now waits up to 30 s for focus and clears a leftover pause (`Pause.ForceUnpauseGame`) before leaving.
- Moving cube and AO box (round 4: "no sunlit spots / no open ground"): each probe's whole area is searched now (5 m and
  3 m around its center) instead of one fixed spot, and the probe centers start with the open points the frame and trunk
  checks already proved sunlit, then the lane downrange of the spawn (6-24 m) and the clay-thrower pad, then open-ground
  candidates; up to 8 probes each. The AO probe is taken from 13 m so the camera's spot is in it, and the box spot must
  be clear of colliders (props, items).
- Mist strength under H3VR vs H3VR2 (round 4 day: +53.1 vs +95.5/255 average): the two numbers come from two different
  cans and clouds. Offline (`mistsim.py`), like for like: can 4's cloud (H3VR2) shown through H3VR's exact pipeline would
  brighten by +101 instead of GT's +111 (0.91 x); can 3's cloud (H3VR) shown through GT would brighten by +52 instead of
  +47. So H3VR's tone curve (ACES with its contrast -15) shows this bright cloud about 10 % less than GT does, which is
  H3VR's own look; most of the difference is the clouds themselves (can 3's cloud brightened its spot 3.1 x in scene
  terms over a brighter background, 87 vs 69/255; can 4's 12.5 x). No compensation of the mist material: it would make
  the mist brighter than H3VR's pipeline shows it.

### Grading versus the user's H3VR screenshots (after round 5)
The user compared three desktop-mirror screenshots of the day level (2560 x 1440): H3VR with its "HDR Color
Correction" on (A), the same with it off (B), and ours, 3.1.0 with Post Processing H3VR (C). The viewpoints differ a
little, so regions were matched by content. Each cell: mean sRGB R G B / hue (degrees) / saturation (HSV) / luma
(Rec.709), 0-255.

| Region | H3VR (on) | H3VR (off) | ours 3.1.0 | ours predicted after the fix |
| --- | --- | --- | --- | --- |
| grass sun | 117 121 59 / 64 / 0.51 / 116 | 104 116 67 / 75 / 0.43 / 110 | 116 119 80 / 66 / 0.33 / 116 | 110 112 73 / 63 / 0.35 / 109 |
| grass shade | 61 68 33 / 72 / 0.52 / 64 | 101 109 69 / 73 / 0.37 / 105 | 82 92 57 / 77 / 0.38 / 87 | 54 62 36 / 78 / 0.42 / 58 |
| gravel sun | 135 126 104 / 43 / 0.22 / 126 | 120 120 102 / 63 / 0.15 / 119 | 145 138 119 / 43 / 0.18 / 138 | 140 130 110 / 41 / 0.21 / 131 |
| gravel shade | 110 105 72 / 51 / 0.35 / 104 | 96 103 75 / 75 / 0.28 / 100 | 86 91 82 / 90 / 0.10 / 89 | 57 60 54 / 91 / 0.11 / 59 |
| pot sun | 175 109 57 / 26 / 0.67 / 119 | 240 142 86 / 22 / 0.64 / 159 | 214 150 93 / 29 / 0.57 / 160 | 210 143 85 / 28 / 0.59 / 153 |
| trunk | 72 70 63 / 48 / 0.11 / 70 | 49 54 51 / 149 / 0.08 / 52 | 76 78 73 / 76 / 0.06 / 77 | 72 72 66 / 58 / 0.09 / 72 |
| conifer | 86 105 68 / 91 / 0.36 / 98 | 72 98 70 / 116 / 0.29 / 90 | 109 129 92 / 92 / 0.29 / 122 | 104 122 84 / 89 / 0.31 / 115 |
| red target | 185 39 20 / 7 / 0.89 / 68 | 158 25 22 / 1 / 0.86 / 53 | 172 27 14 / 5 / 0.92 / 57 | 166 23 13 / 4 / 0.92 / 53 |
| frame beam | 93 80 59 / 37 / 0.36 / 82 | 77 72 60 / 42 / 0.22 / 72 | 101 91 71 / 39 / 0.30 / 91 | 97 84 64 / 38 / 0.34 / 86 |
| boulder | 151 141 110 / 46 / 0.27 / 141 | 111 109 91 / 55 / 0.18 / 108 | 131 123 103 / 43 / 0.21 / 123 | 125 116 95 / 41 / 0.25 / 116 |
| sky | (not in view) | 139 183 222 / 208 / 0.38 / 177 | 165 180 180 / 180 / 0.08 / 177 | - |

Region notes: the pots are different pots in each picture (lit at different angles), and H3VR's gravel-shade crop is
partly sunlit, so those two rows compare poorly; the like-for-like measurement is the shadow edge below.

**What H3VR's "HDR Color Correction" switches.** H3VR's `FVRSceneSettings.UpdateGlobalPostVolumes` enables or disables
only `Vol_CC` (the ColorGrading volume) from `PerformanceOptions.IsPostEnabled_CC`; bloom and AO have their own flags.
So "off" is PPv2 with no grading at all (no exposure, no tonemapper), and "on" is the whole grade.

**The grade, checked on H3VR's own scene.** The two H3VR screenshots differ by a camera rotation, so a homography
(SIFT, 741 RANSAC inliers) registers "off" onto "on" pixel for pixel, giving 130,749 pairs (excluding the gun, the
overlay, and clipped pixels). Binned (12 levels per channel, median, 256 bins), the mod's exact grading model with
H3VR's recorded values (exposure +1 EV, contrast -15 and saturation +3 in ACEScc, temperature +9.5 in ACEScg, then
URP's default ACES, which is the same code family as PPv2's) reproduces "on" from "off" within 3.9/255 mean absolute
error (identity: 12.2). It leaves a small cool bias (R -3.4, G +1.6, B +2.4); a free fit lands at exposure +1.01,
contrast -20, saturation +13, temperature +13.6, tint +4 for 2.4/255. That residual is within what JPEG, recording,
and registration explain, so H3VR's recorded values stay: the grade is right. The unapplied items in H3VR's profile
(curves, channel mixer, lift/gamma/gain, hue shift, color filter) are all neutral, so leaving them out changes nothing.

**The gap is lighting: the day ambient was about 1.9 x too strong.** Our picture and H3VR's, both inverted through the
same grade to scene values, compared at the same canopy shadow on the hill grass below the target pot:

| | Sunlit grass (scene RGB) | Shaded grass | Shade / sun (scene luma) | Display |
| --- | --- | --- | --- | --- |
| H3VR | 0.172 0.192 0.057 | 0.018 0.027 0.010 | 0.133 | 0.29 |
| ours 3.1.0 | 0.189 0.224 0.096 | 0.061 0.066 0.034 | 0.304 | 0.52 |
| ours predicted | 0.174 0.199 0.082 | (scaled) | 0.181 | 0.36 |

The sun is H3VR's (3.64, 3.50, 3.13 linear, matching), so H3VR's effective ambient on that grass is about half of
ours. The cause: the mod projects H3VR's trilight gradient into spherical harmonics with an assumed scale (the old
note "4/N assumes Unity's SH holds irradiance/pi", item 4 of "Unverified"). Unity shades a flat ambient color c as c,
so a surface facing up must receive the cosine-weighted average of the gradient, (equator + 2 sky) / 3 = (0.287,
0.429, 0.529); the game logged (0.540, 0.805, 0.992), 1.88 x too much. The two estimates (1.88 from the convention,
1.9 from the screenshots) agree. H3VR's stored ambient intensity 1.5 is Unity 5's skybox-only multiplier and does not
apply to a gradient. Fix (`Env.TrilightAsUnity`): the projection keeps its shape and is scaled per channel until
Unity's own `SphericalHarmonicsL2.Evaluate` returns that cosine-weighted average (expected scale about 0.53; logged),
so no SH convention is assumed. The night uses H3VR's stored ambient probe and is unchanged. This also makes the shadow
resolve's ambient estimate correct, since it is fitted to the same probe.

**Remaining difference, not grading:** our sunlit grass is less yellow (B 73 predicted vs 59). That is the ground
material (H3VR's vertex-blended Alloy layers rebuilt as overlays), so it is left as it is rather than tuned.

**Fallback (no bundle)** is unaffected: the ambient fix is in the lighting and applies with either grading path, and
in H3VR2 mode too (it is H3VR's lighting, not post-processing).

**Self-test additions:** "the ambient is H3VR's gradient as Unity shades it" (up, down, side, and a slope within 4 %);
"sun shadow as dark as in H3VR" per shadow pair under Post Processing H3VR (shadow over sunlit ground, normalized by
the shadows-off picture, under 0.40; H3VR's screenshot 0.29, ours before 0.44 in round 4).

## Revision 3.2 (plugin 3.2.0; extractor 2.8.0 and cache format 7 unchanged: no re-extract)
Four separate changes; the grading one is described above ("Grading versus the user's H3VR screenshots").

### Grips built in; the grips file removed
The dev-only `Friendly45Range.grips.json` (written on the first level load, read again once a second) is gone: the
plugin neither writes, reads, nor watches it, and the README's adjusting section is removed. The grips are now
constants in `F45Grips.Recipes` (`Position`, `Euler`, `Axis`), taken from the user's file as tuned in the headset.
Compared entry by entry with what the code computes (the geometry rule `Defaults`, logged by the self-test as
"computed"), every value is the same: the user's file holds the computed defaults with all nudges (`move`, `turn`) at
0, with equivalent angles written differently (210 = -150, 270 = -90, 240 = -120). So no prop's grip changes; the
values are baked so that a change of the rule or of a borrowed item can no longer move them. `tools\install.py` no
longer mentions the file; a file left by an older version is not touched and not read. Self-test: "the grips are the
built-in values (the user's tuned grips)" (each prop's first grab point equals the built-in position within 0.5 mm and
rotation within 0.5 degrees, and the count of grab points), "no grips file is created or changed in the plugin
folder". The three file checks (editing changes the next grab, an entry switched off, back on the player's file) are
gone; the old distance-grab check now runs on a free-hold prop.

### The 10-inch plate held from either face
The plate has its 8 rim grips on each face (16). Each back grip is the front grip turned 180 degrees about the rim
radius in the disc's mid-plane: its position is the exact mirror through that plane, and it holds the same hand the
same way from the other side (a literal mirror image of a right hand would be a left hand; per hand, the borrowed pose
asset provides the left and right poses as before, so the thumb sits on the corresponding face for either hand). The
choice is the game's own: `InteractionHand.GetBestGrabPoint` scores each grab point by its distance from the hand's
hover point, multiplied by up to 1.25 by the angle between the hand's palm and the grab point's hold pose when
`GrabPoint.rotationWeighting` is on (set on all 16), so at one rim position the face the palm is on wins. A distance
(laser) grab keeps today's choice: the back-face grips are switched off for the duration of `InteractionHand.DistanceGrab`
(Harmony prefix and postfix). H3VR's own plate has no authored grab points: H3VR holds it wherever the hand touches it,
so either face worked there. Self-test: for each of the 16 grips and each hand, the plate is put so that grip's hold
pose is at the palm and the game's own grab chooses (pass: that grip every time, the other face never, held where the
grip says); a distance grab picks a front-face grip and the back ones are on again afterward.

### The pots palmed on their outer wall
Each pot gets 8 wall grips around its axis besides its 8 rim grips. Pose survey (the game's items with a wide, open,
round hold, from `notes\analysis\h2_grabpoints.txt`): the bowls (`LootItem_Bowl_Small`, `LootItem_Bowl_Large`, held
from the side) are the only open curved-hand poses of a comparable radius; the thermos and the glass are 70 mm
cylinders (fingers would go deep into a pot), the mugs are handle grips, the plates edge grips. So the small pot borrows
the small bowl's `_Grab` and the large pot the large bowl's. Placement (`F45Grips.SideGrip`): the bowl's grip is put on
the pot with the same relation to the pot's wall as the right palm has to the bowl's side: the palm's outward
direction from the bowl's axis becomes the wall's outward normal, tilted with the pot's taper (measured from the mesh
at 30, 50, and 70 % of the height), the bowl's up becomes up along the wall, at mid-height, with the palm's clearance
from the bowl's widest radius (clamped to 5-30 mm). The rim grips stay as they are; the game's choice (distance from the
hand, rotation-weighted) takes the rim grip when the hand is at the rim and the wall grip at the wall; the rim grips
sit 5 mm below the rim's top and the wall grips at mid-height, so a hand at the rim is nearer the rim grip. A
distance grab keeps the rim grips (the wall grips are switched off during it, as the plate's back face). Breaking is
not touched (the grips only change how the pot is held). Not known before a run: whether the bowl poses' palms are on
the bowls' sides (the log line "side grip ... on the item: palm N mm from its axis" says), and how far the posed
fingers go into the wall. Self-test, per pot size and hand: the rim grip chosen at the rim and the wall grip at the
wall, held where the grip says; the deepest hand bone (bones of the hand's skinned meshes as 9 mm spheres) inside the
pot's outer cone, in millimeters; pictures `grip_<pot>_palm_<hand>_a/b`; and a palmed pot dropped from 3 m breaks.
If the penetration is large or the pose looks wrong, the next step is an outward offset per pot from the measured
depth, or a pose built from finger curls, which the game's hand system does not offer ready-made (poses are authored
assets per grab point).

**Day check 43** ("can mist visible from 7 m", 147.7 -> 149.1 against 8/255) failed in round 1's day run only. It
measures the game's mist particles against the background, and round 1 measured it under the washed-out H3VR grading
(now the default). To watch in round 2; if it still fails under exact grading, it is the brighter ACES picture, not a
mist fault.

## Revision 3.3 (plugin 3.3.0; extractor 2.8.0 and cache format 7 unchanged: no re-extract; shader bundle unchanged)

### Spooky 45 as dark as H3VR's
The user found the night much too bright. Three values the mod had added on top of H3VR's data made it so, all tuned
by eye against H3VR's thumbnail under H3VR2's tone curve: the night ambient at 3 times H3VR's, a 0.6 moon H3VR does not
have, and a night exposure 0.43 EV lower to keep that tuning under H3VR's grading. From the night scene (level39): its
ambient is Skybox mode, intensity 0.4, and the stored probe (DC about 0.0041 / 0.0041 / 0.0047, equal to the scene's
indirect specular color) already holds that 0.4, in Unity's own SH form; so x1 is what Unity 5.6 shaded with, and no
conversion is needed (unlike the day's trilight, `Env.TrilightAsUnity`). The scene has no lightmaps, baked and realtime
GI are off, its light probes can only hold the ambient, fog is off, the sky is StarLitSky1 at exposure 0.6 and tint
0.5, and the post-processing volumes are the day's (ACES, +1 EV, contrast -15, saturation +3, temperature 9.5). Its one
light is the spot over the item kiosk (below). Changes:
- Ambient x1 of the stored probe; moon off; the night uses the day's exposure (`F45PostFx.NightExposureOffset` gone,
  and the self-test's night tone table with it).
- Configuration: new keys, so an old config's 3 and 0.6 cannot keep the level bright: `Lighting.NightAmbient`
  (default 1 = H3VR) and `Lighting.NightMoon` (default 0 = none). The old `NightAmbientIntensity` and
  `NightMoonIntensity` are not read; when the file still holds other values than their old defaults, one log line per
  game start names them and the new keys.
- Predicted levels (H3VR grading, ambient x1, no moon; ground albedo about 0.057 from the day): unlit ground 0-1/255;
  the lamp's pool (its height 2.14 m, aimed 22 degrees down, URP's cone with inner angle 57) brightest about 1.75 m in
  front of the lamp at about 11/255, 4-11 from 1.25 to 2.5 m in front, under 1 directly below it and beyond 3.5 m
  (bluish); the tree line 0-1; the sky mostly 0-2 with the stars. (Research gave 12-16 under the lamp, from distance
  alone; the cone's falloff lowers the near part.) H3VR's own night thumbnail agrees in the large: mean 5.7/255, 74 % of its pixels at or
  below 2/255, the lamp's pool the only lit area (a 1920 x 1020 JPEG from another viewpoint, with props on the bench:
  a check of the darkness and of a lit pool, not of exact pool values).

### The lamp (the Vendo's light)
H3VR's spawner panel (`ItemSpawnerPanelV2`, at (-1.38, 0.83, -1.10)) has no light, renderer, or emissive material: it
is a world-space UI canvas, drawn unlit at full brightness (so it reads as glowing at night and blooms under +1 EV),
the same by day and night, whatever page is open. The night's light is the spot "AlloySphereLight" above and behind it
at (-2.19, 2.16, -1.11), aimed +X and 22 degrees down over the bench: Realtime, color (1.006, 1.104, 1.2), intensity 1,
range 5.53, angle 95, soft shadows at High, a cookie; the day scene has no such light. The mod builds it in the night
level only (from the cache's night lights), just in front of the Vendo's face (moved forward out of the deeper Vendo
since 1.1; height, aim, range, and color kept), as URP's own spot with H3VR's values; render mode Auto (3.2: forced
pixel). URP's falloff is the inverse square with the lightmapper's range window; H3VR's Alloy shaders use a windowed
1/(d^2+1); at 2-4.5 m, where the lamp lights the ground, the two are within about 20 %, so the intensity stays H3VR's.
URP's light cookies are off in the game's settings: the pool gets URP's smooth cone (inner angle 0.6 x 95). Shadows:
H3VR's lamp casts soft shadows; the mod's shadow pass draws the sun's cascades only, and a spot shadow would need a
perspective map and its own resolve, so the lamp casts none for now. It is part of the level and goes with it.

URP's spot does light the level. Run 1.3 had called it dead (pool 0.0057 lit, 0.0054 unlit) and 3.2's check said the
same, but both compared whole-picture means, in which the pool's few percent of the pixels vanished under the bright x3
ambient and the moon. The difference of 3.2.0's own night pictures `light_pool` and `light_pool_off` (taken before that
run's pause) is a clear spot pool on the ground and the folding table, about 9/255 brighter in its middle under 3.2's
night settings, up to tens of levels on the table's top; nothing else changes. The files agree: every one of Footlong
Standard's 880 forward variants carries `_CLUSTER_LIGHT_LOOP` (the game's Forward+ renderer; the variant list read from
the converted bundle, `notes\analysis\h2_fs_variants.txt`), the non-lightmapped, fog-less ones included, and the
pipeline asset allows per-pixel additional lights. So the moon never had a reason (it was added for a light thought
dead), and route (a), URP's own light, is what the night uses. The night self-test still records the diagnosis the plan
asked for (stage "night lighting and the Vendo lamp", `AutotestNight.cs`), read per point now: the picture camera's own cull
(is the lamp a visible light), URP's state right after that camera drew (the cluster and additional-light keywords,
`_FPParams0` with the local light count, the first entries of the additional-light arrays, the renderer's rendering
mode), the pipeline asset's light settings, the lamp's light data, and test cubes in the pool with the level's material,
a game item's material (LootItem_Plate_Small's, and the item itself), and URP's Lit. If nothing lights, the pool is
photographed again with one change at a time (render mode, a point light, 20 x the intensity, the object on layer 3,
a 1000 m far clip). The fallback through the resolve pass (multiply by 1 + lamp / ambient, which would over-brighten
emissive surfaces near the lamp and need a bundle rebuild) is not needed and not built.

Self-test (night): the ambient as Unity shades it (the ambient probe and the light probes at the spawn) within 3 % of
H3VR's probe x1; the lamp with H3VR's values; the ground in front of the Vendo with and without it (at least 3 times
the unlit level); the pool against a prediction per read point (URP's light formula at that point, H3VR's ambient,
the point's albedo calibrated from a picture with a known flat ambient, H3VR's grading table), within 6/255; unlit
ground 5-9 m from the spawn beyond the lamp's range at most 3/255. By day: no lamp. In the Hub: no Friendly 45 light.

### Pots: the side grip moved to the rim, the taper measured, the checks made reliable
The bowl's pose, read from its HandPoseAsset bones (`LootItem_BowlSmall_Grab`, the same hand for the large bowl): the
hand comes from outside, the four fingers lie along the outer wall below the rim (tips 20-60 mm outside it on the bowl
itself), and the thumb reaches over the rim to the inside; the point the game holds by (`GetPalmHoldPose`) is the
grip's center, 22 mm inside the rim's outer edge and 55 mm below its top, so on the bowl it lies inside the wall. It is
not a hand under the bowl, and not a palm flat on a wall. 3.2 put that point 5 mm outside the pot's wall at mid-height,
with the bowl's outward direction as the wall's normal: the thumb touched the wall and the fingers stood 4-8 cm off it.
No H3VR2 item has a flat-palm pose (surveyed: the bowls, the box-edge grips of the air purifier, fryer, and waste bin,
the tablet, the white-noise machine, the glasses, mugs, plates, and thermos). Both the bowls and the pots have a
vertical rim band (23 mm and 50 mm tall), so the side grip now keeps the bowl hold's exact relation to the rim's outer
top edge: the bowl's edge to the pot's edge, its up to the pot's axis, its outward direction to the pot's. Offline with
the pose bones and the pot profile: no bone center inside the pot's shell (the large pot's middle-finger joint 1 mm),
the thumb tip inside the pot's opening 14-19 mm from its inner wall, the fingertips 20-60 mm off the outer wall as on
the bowl. The plugin logs the same check at load ("deepest bone center ... inside the pot's shell").
- Taper: 3.2 read the largest radius in thin bands at 30, 50, and 70 % of the height; the pot mesh (204 vertices) has
  rings only at the base (-150 mm), the inside floor (-130), the rim band's foot (100), and the rim (150), so the bands
  were empty, each fell back to the overall radius, and the taper read 0. Now the profile is the rings' upper convex
  hull (outer) and the rings inside it (inner, floor): the outer wall runs from 107 to 149 mm radius over 250 mm, 9.6
  degrees.
- Checks: 3.2 reused one pot, which broke in its first grab (the desktop rig's hold target is far off: the pot hit the
  ground at 60 m/s), and every later grab found nothing. Now each grab takes the next intact pot of the kind in turn,
  each put back where it lay, and the pot (any breakable being grabbed by the test, pigeons too) takes no collision
  damage while it is moved (`F45Shatter.TestProtected`, test only). All 16 grips of each pot are chosen with each hand,
  as for the plate (pass: that grip every time; held-where-the-grip-says is reported, as the desktop hand reads far
  off); the pictures `grip_<pot>_palm_<hand>_a/b` are taken for side grip 0 whatever was chosen; the deepest drawn hand
  bone in the pot's shell is reported. The 3 m drop check is replaced: H3VR's collision rule gives an undamaged pot about
  640 of its 1000 at the 7 m/s it reaches, so a fresh pot survives that fall (as in H3VR); a pot held by its side grip
  is shot instead, and must break and leave the hand.

### Day check 37 (the clay-thrower pad)
Its pictures now also have the sun shadows off, like the boundary pictures before them: the check is about the pad's
material and light (2.4's dark top), and with 3.2's shadows the thrower's and the trees' shadows fell on its read
points. At night (H3VR's ambient only) the top passes when within 3/255 of the ground beside it.

## Revision 3.4 (plugin 3.4.0; shader bundle rebuilt: `F45Common.hlsl`; extractor and cache unchanged)

### Bright bands in shadows at close range (the squiggles back)
3.3's close grip picture (camera 0.36 m above the ground) showed bright, dithered bands 3-5 pixels tall along the far
edges of the grass patches inside shadows. The ground's overlay layers lie 1.5 mm apart (up to 4.5 mm for the third);
seen at a grazing angle, a layer's far edge is a depth jump along the view ray of several centimeters. 3.1's normal took
samples 2 pixels apart, which straddle that jump; at close range those are millimeters apart across the view, so the
jump tipped the reconstructed normal sideways by tens of degrees, away from the sun: the resolve's factor
A / (A + S n.l) went toward 1 and the band showed unshadowed. The normal now comes from samples a fixed distance apart in
the world (k pixels each way, k spanning 8 cm across the view at that depth, 2-24 pixels), accepted when the four
samples lie on their plane through the center within 12 mm plus 3 % of their distance (the layers' 4.5 mm then tips it
by about 3 degrees at most, however magnified); otherwise half the spacing is tried twice, then 3.1's pixel normal
(object edges, small or strongly curved objects). Self-test (day): "no bright bands inside shadows close to the ground
at a grazing angle", at 3.3's view beside the spawn and at a tree-shadow point 2.2 m away from a camera 0.34 m up: per
view a picture with shadows off, one at High, and one at High with 3.1's normals forced (`F45Pass.PixelNormals`, test
only, to prove the view shows the fault); bands are pixels in a shadow whose High/Off ratio is 0.3 above the median of
their column 5 pixels up and down (sunflecks are taller and do not count); pass at most 0.4 % of the shadowed pixels
and at most a quarter of 3.1's.

### The large pot's side grips never chosen
The game scores a grab point by the distance from the hand's hover point to the grab point's own position (point
shape), times up to 1.25 for the palm's rotation, times `GrabPoint.grabDistanceMul`, and takes the smallest
(`InteractionHand.GetBestGrabPoint`, `GrabPoint.GetNearestDistance`). The rim grips' position (the plate's edge grab
point) is 46 mm from the palm that holds them; the side grips' (the bowl's grab point, its bottom center) 50 mm on the
small pot and 86 mm on the large one. With the hand in a large-pot side grip's pose, the rim grip above it is nearer
than the side grip's own point: 3.3's run chose it 16 of 16 times; on the small pot the side grip won. The side grips
now carry a distance multiplier: from the poses, the interval in which every grip wins when the hand is in its own
pose (both hands, all 16 grips), and its geometric middle. With the hover point at the palm: large pot 0.334-0.804, so
0.518; small pot 0.468-1.350, so 0.795 (each with a margin of about 1.6 both ways; `notes\analysis\h2_pot_grip_choice.py`).
The hover point's offset from the palm is measured on each hand once it is live (`F45Grips.TrackHover`) and the
multipliers are recomputed from it. On the desktop rig the hover point hangs at the untracked controller, far from the
hand's palm, so the choice checks put it at the palm for the grab (logged with the measured offset), and a miss now
reports the game's scores of the wanted grip and its two best rivals.

### Grip pictures and check 72
- The game draws the posed hand at the grab point (`HandAnimator.GrabPoseToLocalSpace`), so the hand is wherever the
  held item is; 3.3 aimed at the unanimated palm, which on the desktop rig is the untracked hand's rest spot, and showed
  bare ground. The pictures now aim at the hand on the held item, from outside the item, with the camera moving with
  it. The pots' penetration read 0 mm in 3.3 for the same reason (the drawn hand was elsewhere); it now measures the
  drawn hand on the pot.
- Check 72 ("breaking a held prop releases the hand") read "held: False" while check 69 (the same pot kind, a side
  grip, shot) passed. 72 used the long direct grab (the prop 3 cm in front of the palm, 2 s, unprotected), during which
  the desktop rig's far-off hold target dragged the pot away so the hand no longer held it at the shot; 69 used the
  short protected grab. 72 now uses the short protected grab too (a pot by its rim grip), and reports whether it broke
  before the shot.

### Night checks at H3VR's darkness
- Boundary (check 37): both sides read 0-1/255; the night passes within 3/255, like the pad.
- Post-processing color (106): the night pictures are 99.8 % black, and the whole-picture saturation counted 1/255
  pixels with one channel lit as fully saturated (0.045 vs 0.107 was noise). Over the pixels with some light (brightest
  channel at least 8/255) H3VR's grading is the more saturated, 0.47 vs 0.38. The check now compares that, when both
  pictures have at least 500 such pixels.
- Ambient occlusion (109): by day only; at night the check is that the pass draws (a 7 % darkening of the 5/255 pool is
  below one level).

### The Vendo's glow, measured (no change)
From 3.3's night log and pictures: the Vendo's screen is four world-space UI canvases (unlit, as H3VR's panel); its
body is Footlong Standard (lit), with a blue emissive spawn-tray strip (`VendoMK1-PanelGlow`, emission (0, 0.43, 1.0))
and unlit indicator lamps. H3VR's panel (`notes\analysis\h1_panel_ui.txt`): a full-panel 9-slice backing of mean gray
0.153 (sRGB) at full opacity, white text, and red-tinted buttons (1, 0.33, 0.33, alpha 0.54) over a 0.63 gray sprite,
all on the default UI material. Under H3VR's grading its backing shows at about 34/255, white text about 220, the
buttons about 100. The Vendo's screen in `lamp_pool_on`: backing 32/255 (median), labels 60-120, white text about 220.
So the Vendo's screen already reads as H3VR's panel did: an unlit dark panel with bright text, the same levels under the
same grading, the text above the bloom threshold in both. Nothing is changed.

## Revision 3.5 (plugin 3.5.0; shader bundle rebuilt: `F45Common.hlsl`, `F45Resolve.shader`; extractor and cache unchanged)

### The normal: compiler warnings, the spacing per axis, and where it still falls back
- 3.4's bundle build warned "use of potentially uninitialized variable (F45Normal)" and "integer divides may be much
  slower". The function returned from inside its loop and after it; it now has one exit with the result set on every
  path, and the spacing is halved with unsigned shifts.
- 3.4 chose one spacing from the pixel's size across the view and used it for both screen axes. Down the screen at a
  grazing angle a pixel covers far more ground (about 13 cm at 6 m from a camera 0.36 m up), so the vertical samples
  landed a meter or more away. The spacing is now chosen per axis: across the view from the pixel's width, down the
  screen from the shorter of the two one-pixel steps (so a layer's jump on one side does not count), each about 8 cm,
  2-24 pixels.
- 3.4's band masks (made offline from its pictures, same rule as the check): in close_grazing_spawn the marked pixels
  lie on the outlines of the bin, the logs, and the plants, on plant blades, and as short dashes on the mid-distance
  ground in shadow; in close_grazing_shadow most lie in the trees' foliage (sunflecks and leaf self-shadowing, real
  light), some on the ground. The check now separates them: a fourth picture with the foliage hidden marks the foliage
  (not counted), pixel rays 3 rows up and down mark object outlines (hit distances not smooth: not counted), and the
  rest are counted, with the ground share reported. A fifth picture marks in magenta every pixel whose normal falls
  back to 3.1's pixel normal (resolve mode 2, test only), and the check reports how many of the counted bands are such
  pixels. Mask images: `<view>_bands.png` (magenta counted, cyan foliage, yellow outlines) and `<view>_fallback.png`.

### The small pot's rim grips in the choice check
3.4's check put the hand's hover point at the palm for the grab. With it there, the hand in rim grip i's pose is 46 mm
from grip i's own point and 29 mm from its neighbor's (the plate pose's palm sits toward the next grip around the small
rim), so the game took the neighbor every time; 3.4 also logged the hands' real hover point, 27 mm from the palm,
mirrored between the hands (0.024, -0.008, -0.010 m in the palm's frame): the hand's own offset, not a rig artifact. With
it the same scoring gives grip i 37 mm and the neighbor 40 mm on the small pot (large pot 37 vs 87):
`notes\analysis\h2_pot_rim_choice.py`. So in the headset a rim grab keeps the grip the hand is in, as before 3.2 (the
rim grips, their points, and the scoring are unchanged since 2.9; the side multiplier does not enter a rim-to-rim
choice). The check now leaves the hover point where the hand has it (it is moved to the palm only when more than 25 cm
away, an untracked rig), and keeps its strict expectation.

### The side grips fitted to the glove's skin
3.4's bone measure (bones as 9 mm spheres) read 0 mm while its picture showed the small pot's thumb tip in the rim's
inner edge. At load, once the player's gloves are bound, the glove's skinned mesh is posed with the side grip's hand
pose (its 26 bones set to the pose, baked, put back at once), each vertex is taken into the pot's frame, and its depth
in the pot's shell is measured (`ShellDepth` now also stops at the rim's top). If it is over 1 mm, the side grips move
by the smallest offset, up along the axis 0-15 mm and in or out 0-10 mm, that clears both hands; again when the player
changes gloves. Logged per pot ("glove skin ... deepest N mm"). The self-test now measures the drawn hand's skin the
same way (every vertex of the hand's meshes as drawn) and checks it at most 3 mm into the shell.

## Revision 3.6 (plugin 3.6.0; shader bundle rebuilt: `F45Common.hlsl`, `F45Resolve.shader`, self-test mode only)

### The remaining ground bands: 3.5's explanation was wrong
3.5 put the remaining bands down to the pixel-normal fallback on mid-distance ground. Its run marked the fallback
pixels: 112 of the 2053 counted band pixels in close_grazing_spawn and 67 of 1660 in close_grazing_shadow were
fallback pixels, so the fallback is not the cause. What its masks show, by eye: the bin's lower edge, the logs' and the
trunks' sides, plant blades and their edges, and thin one-pixel dashes on distant shadowed ground near the horizon; the
near and middle ground is clean. At such a grazing angle (1-2 degrees at 10-15 m from a camera 0.36 m up) one pixel
row covers half a meter of ground, so a sunfleck through the leaves, or a step of the shadow map's texels, becomes a
dash one pixel tall, which the rule (a pixel 0.3 above the median of its column 5 pixels up and down) counts as a band.
The ground's layers cannot tip the normal there: their 4.5 mm over the 2-24-pixel baseline is a degree or two.
- The check now takes a control picture with world up as every pixel's normal (resolve mode 3, test only; the flat
  ground's true normal). A counted band on the ground that the control shows too comes from the shadow itself, not from
  the normal, and is reported apart ("shadow detail", green in the mask) rather than counted.
- Object outlines are now tested along both screen axes (3.5 tested rows only and missed the sides of trunks and
  blades).
- What stays counted is what the normal causes. If the far-field dashes turn out to be the normal after all (absent in
  the control), the treatment would be to blend the normal toward the cascade's geometric up with distance, not to move
  the limit.

### The glove fit and the drawn-hand check disagreed
3.5's load-time fit read 3.2 mm (small pot, left hand) and 5.4 mm (large pot, right hand) of glove skin in the pot,
while the check read 0.0 mm with "nearest bone none". The check had baked the hand objects' own renderers, which are not
the glove that is drawn; it found no vertex near the pot. It now bakes the glove's meshes (`Gloves.GetRoot`), reports
how many vertices it read, and fails when it read none.
- Both hands alike: the left hand's pose is the right's mirror image through the grab point's own y-z plane. The side
  grip took its outward direction toward the right palm, 16 degrees off that plane, so the left hand sat about 3.5 mm
  nearer the axis than the right on the pot (hence the left hand deepest on one pot, the right on the other). The
  direction is now taken in the mirror plane, so both hands sit alike.
- No shift cleared the skin (3.5: up 0-15 mm, in or out 10 mm): the hand straddles the rim with the thumb inside and the
  fingers outside, and where the pot's rim is thicker than the bowl's (the large pot's rim band is 15 mm thick, the
  bowl's 10 mm), moving out frees the thumb and pushes the fingers in, and moving in the reverse. The fit now also turns
  the grip about the rim's tangent through the rim's outer top edge (12 degrees either way) and takes the shallowest
  result, then the smallest change; it reports where on the hand (the nearest of the pose's bones) and where on the pot
  (under the rim's top, inside the outer or inner wall, in the base) the deepest skin is. Accepted: up to about 3 mm of
  glove skin in the clay where the rest of the hand sits well.

## Revision 3.7 (plugin 3.7.0, extractor 2.9.0: re-extract; shader bundle rebuilt: new `F45Normals.shader`, `F45Resolve.shader`, `F45Common.hlsl`, the builder's list)

### Foliage: the needles in the sun's shadow were not darkened
Measured on the needle pixels of the fir crowns (hue 82-165 degrees, saturation over 0.08, bright blue sky left out),
luma percentiles:

| picture | p10 | p25 | p50 | p75 | p90 | p50/p90 |
|---|---|---|---|---|---|---|
| H3VR's screenshot (graded) | 37.6 | 43.3 | 67.7 | 115.3 | 144.1 | 0.47 |
| H3VR's screenshot, color correction off | 42.9 | 50.2 | 78.2 | 120.2 | 144.5 | 0.54 |
| 3.6, post_h3vr | 42.7 | 75.4 | 111.8 | 132.1 | 146.6 | 0.76 |

The sunlit needles match (p90); the middle and the lower quarter were 35-45 levels too bright. Every picture's fir
crowns are the same species set (Fir 01-08 with one needle material), so the figures are per crown group, not per
species.

Causes, by measured effect:
1. The resolve's normal on foliage. The resolve rebuilds a pixel's normal from the depth buffer; on needle cards (thin,
   two-sided, overlapping) that normal is noise, and where it faced away from the sun the resolve left the pixel at full
   brightness (n.l <= 0 gives a factor of 1). In close_grazing_shadow, of the foliage pixels the world-up control puts in
   shadow (61221 px), 3.6 left 50 % at full brightness (High/Off at least 0.97; the pixel-normal fallback was only 7 % of
   them) and averaged 0.81, against 0.56 with world up. The game lights those cards with their mesh normals (its Shader
   Graph Lit does not turn them toward the eye), which point out of the crown: n.l median 0.64, 13 % at or below 0.
2. Not causes, checked: the shadow map holds the self-shadowing (79 % of the foliage pixels read some shadow); H3VR's
   tree meshes carry no ambient occlusion in their vertex colors (R wind, G 0, B noise, A 1); the needle texture's
   occlusion is already in the cache's ORM map; the ambient matches H3VR's gradient within 1.4 % (check 102).
3. H3VR's leaf shader adds translucency (NatureManufacture Tree_Leaves_Specular: _Translucency 50, color (0.242, 0.294,
   0.173), _TransShadow 0, so it is not shadowed). It brightens shadowed needles in H3VR, the opposite direction; its
   size could not be read from the compiled shader, so it is not modeled.

Fix: the plugin tags every renderer with an alpha-tested material that is not a ground layer with a rendering layer bit
(1 << 20; URP's rendering layers are off in the game, so nothing else reads it). Before the resolve, the shading draws
those renderers once more with `Hidden/Friendly45/Normals` as the override shader (each keeps its own material, alpha
clip included) into a float target with a depth buffer of its own: the world-space mesh normal and the eye depth. The
resolve uses that normal where the stored depth matches the camera's (within 5 cm or 3 %); everywhere else, and in the
test modes 1-3, it keeps 3.6's. The ground is not tagged, so its bands and the MSAA outline fixes are unchanged.

Expected: the shadowed foliage reaches about the world-up control's darkening (close_grazing_shadow: left at full
brightness about 13 %, from 50 %; mean about 0.56-0.6, from 0.81), and the crowns' p50/p90 falls from 0.76 toward
H3VR's 0.47-0.54 (an estimate: no picture with mesh normals could be taken without the game).

Self-test: "the trees' needles and leaves darken in the sun's shadow" (at most 25 % left at full brightness, and at most
half of 3.6's, with a picture of 3.6's resolve for comparison, `_foliagedepthnormals`), and "the trees' crowns as dark
inside as in H3VR" (p50/p90 in the post_h3vr picture's crown boxes within 0.40-0.58).

### Color: the grass grayer, bluer, and greener than H3VR's
Sunlit hill grass in the same view: H3VR (125, 123, 66), saturation 0.47; 3.6 (137, 144, 93), saturation 0.36.
H3VR drew all of its terrain (CloseTerrain_UVTest_Post_New, HickockTerrain_InnerRing_New, HickockTerrain_OuterRing_New),
its weighted-blend grass, and some bark with `_SPECULARHIGHLIGHTS_OFF` and `_GLOSSYREFLECTIONS_OFF`. The cache's
Footlong Standard materials had both on: the sun's highlight (roughness 0.92, F0 0.04) and the sky's reflection add a
nearly neutral term that, on the dark saturated grass (albedo about (54, 62, 32)), lifts blue most. A model of the
grass (H3VR's texture mean times its tint, the level's sun and ambient, URP's specular terms, H3VR's grading) gives
(131, 141, 85), saturation 0.39, with them, and (118, 130, 64), saturation 0.51, without: the first matches 3.6, the
second H3VR's saturation and level.

Fix: the extractor (2.9.0) records `specOff` where H3VR's material had both keywords; the plugin turns on Footlong
Standard's `_SPECULARHIGHLIGHTS_OFF` and `_ENVIRONMENTREFLECTIONS_OFF` (with no highlight, URP takes the ambient's flat
color for reflections, as H3VR's `_GLOSSYREFLECTIONS_OFF` did) on such materials when they are opaque: the game's
shader has that variant with and without a normal map (H3VR2's own materials use it), none with alpha test, so the
ground's alpha-tested overlays (gravel, wood chips, mountain soil) keep theirs. Self-test: "H3VR's terrain without
specular highlights or sky reflections".

Not fixed, found: the gravel near the firing line is grayer than H3VR's ((130, 124, 111), saturation 0.15, against
(137, 123, 101), 0.26). H3VR's color there fits about half gravel, 40 % wood chips, and 10 % mountain soil in a smooth
blend; the cache follows H3VR's vertex weights, and H3VR's own blend of them graded predicts (126, 122, 84). The
difference is in how the overlays read (pure patches of a gray gravel texture with grass between them) and possibly in
Alloy's blend, which could not be read; the specular change brightens nothing there. The remaining hue difference of
the grass (H3VR 57 degrees, ours about 70 after the fix by the model) is also open.

### 3.7.1 (plugin 3.7.1; no bundle rebuild, no re-extract)
- 3.7.0 threw in the render graph whenever ambient occlusion was on ("ArgumentNullException" from
  `MaterialPropertyBlock.SetTexture` in `F45Pass.Draw`): RenderGraph pools pass data, and an AO pass reused a
  `DrawData` a resolve had left with the foliage flag set, so it bound a stale handle (null). The failed frame's whole
  graph was dropped. Every field is now set on every use; the resolve binds the foliage target only when its texture is
  really there, and otherwise binds black and sets mode y to 0 (3.6's normals). The pictures with AO off (the foliage,
  band, and crown checks) were not affected.
- The foliage check counted needles the game lit from the side away from the sun as "left at full brightness": their
  mesh normal faces away, the game gave them ambient only, and no shadow can darken them (3.7.0: those pixels had a
  median of 72/255 in the shadows-off picture, against 143 for the darkened ones). It now counts only the shadowed
  needles the game lit with the sun (shadows off at least 0.75 x the median of the foliage in sunlight). On 3.7.0's
  pictures: close_grazing_spawn 17.9 % left (3.6: 25.9 %), close_grazing_shadow 7.9 % (3.6: 48.0 %). Pass: at most
  20 %, and at most 0.75 x 3.6's where 3.6 left 10 % or more. "The foliage normals pass drew" is a check of its own.
- Crowns: 3.7.0 measured p50/p90 0.64 (3.6: 0.76; H3VR 0.47). H3VR's figure comes from a near fir filling its box; the
  post_h3vr boxes hold farther firs against the sky, so the two are not like for like. A second picture of the same view
  with 3.6's normals on the foliage now shows what the mesh normals change there.
- Color: 3.7.0's sunlit hill grass measured (122, 132, 67), saturation 0.49 (predicted (124, 133, 72); 3.6 (137, 144, 93),
  0.36; H3VR (125, 123, 66), 0.47). The gravel is unchanged at (130, 124, 111), as expected (the overlays keep their
  specular).

## Revision 3.8 (plugin 3.8.0; no bundle rebuild, no re-extract): benchmark, and the settings cleaned up

### Benchmark (self-test stage, `-f45-bench`)
VR cost cannot be read from the self-test's 1600x900 pictures or its desktop frame time, so the benchmark renders
what a headset renders. It uses two eye cameras 64 mm apart, each drawing the whole frame into its own off-screen target:
the game runs OpenXR multi-pass, so each eye is a full URP camera render.
- Per eye: 2016x2240 (SteamVR's 100 % for a Valve Index; the game's Render Scale "Quest (1.0x)" is the headset's own
  recommended size), vertical field of view 104 degrees, MSAA 2 (the game's default "Quest (2x MSAA)"), HDR and
  post-processing as the head camera.
- The head camera and every other on-screen camera are off; vSyncCount 0 and targetFrameRate -1.
- Two cameras cull twice where XR multi-pass culls once, so culling CPU time is slightly overstated. The mod's shadow
  map is fitted once per frame for both eyes, as in the headset.

Spots: spawn_downrange, range_far (300 m downrange), densest_trees (the direction from the spawn with the most foliage
within 200 m), ground_close (45 cm up, grazing), tables_behind, behind, foliage_near, and a pan (-100 to +100 degrees
of yaw over at least 6 s).

Settings, one at a time from the defaults:
- base (High, AO off, H3VR grading, Full Res);
- shadow_off, shadow_medium, shadow_ultra;
- foliage_normals_off, ao_on, post_h3vr2;
- tex_half, tex_quarter, tex_eighth;
- base_again.

Each spot gets 0.75 s of warm-up and 3 s of measurement.

Recorded per row:
- wall frame time (average, p50, p95, p99);
- CPU (frame, main thread, render thread) and GPU time from FrameTimingManager when the player has it on;
- every profiler counter this player supplies (draw calls, batches, SetPass calls, triangles, vertices, shadow casters,
  memory, GC; the log lists which are valid);
- the mod's passes' ProfilingSampler CPU and GPU times where recording works;
- managed allocations per frame;
- a CPU estimate of what the left eye sees (renderers, triangles, each LOD group's active level) and the casters inside
  each cascade's culling planes.

The census (JSON) holds:
- load time and memory (textures, the level's meshes);
- renderers, materials, and LOD groups;
- rigidbodies awake while idle;
- colliders by kind;
- behaviours with Update, LateUpdate, or FixedUpdate;
- particle systems, audio sources, and lights.

Repeatability: base is measured first and last; the log gives the change per spot and the spread of the three thirds of
each window. A frame-rate cap is flagged when a row sits at a round frame time.

The mod's own passes are also measured by difference:
- shadows: base minus shadow_off;
- foliage normals: base minus foliage_normals_off;
- AO: ao_on minus base;
- grading: base minus post_h3vr2.

A left-eye picture per spot and setting (`bench\`) is the reference for proving that an optimization leaves the picture
unchanged.

### Settings: only real steps
- Shadow Quality was Ultra, High, Medium, Low, Potato, and Turbo Potato.
  - Low, Potato, and Turbo Potato all drew no shadows, and no other setting follows the level, so they were the same
    picture at the same cost. Low and Potato are removed; Turbo Potato stays as the bottom step, as the user asked.
  - Now: Ultra (4 cascades to 320 m, 2048x2048 atlas, 1024 per cascade), High (2 cascades to 160 m, 2048x1024),
    Medium (1 cascade to 80 m, 1024), Turbo Potato (none).
  - A config holding Low or Potato reads as Turbo Potato, with one log line. Without this mapping, BepInEx's list check
    would have turned it into Ultra.
- Texture Quality (Full, Half, Quarter, Eighth: 0-3 top mip levels left out), Ambient Occlusion, and Post Processing are
  each real steps and stay.
- Every config entry in Graphics, Lighting, and Debug is read by the code and stays.
- Entries no setting reads any more (BepInEx keeps such "orphaned" entries and writes them back) are removed from the
  file with one log line. In practice these are the pre-3.3 Lighting.NightAmbientIntensity and NightMoonIntensity.
- New self-test check: each value's picture (from 60 m above, behind the range) differs from its neighbor's (at least
  0.05/255 mean luma or 0.1 % of pixels over 4/255). By night the shadow row is not compared: no level has sun shadows
  there, as in H3VR.

### 3.8.1: baseline (3.8.0, RTX 5090 desktop, 2 x 2016x2240, MSAA 2) and round 1
Baseline, means over the seven fixed spots:

| level, setting | frame (ms) | draw calls | SetPass | triangles |
|---|---|---|---|---|
| day, base (High) | 2.01 | 2150-2960 | 1226-1415 | 3.6-4.0 M |
| day, shadows off | 1.32 | 570-1080 | 68-124 | 1.35-1.53 M |
| day, foliage normals off | 1.87 | 2010-2675 | 1162-1320 | 3.4-3.55 M |
| day, Medium / Ultra | 1.93 / 2.19 | 2251 / 4533 (spawn) | 862 / 2470 | 3.07 / 6.0 M |
| day, AO on / H3VR2 post | 2.26 / 1.82 | | | |
| night, base | 1.26 | about 1060 | about 134 | 1.5 M |
| night, AO on / H3VR2 post | 1.83 / 1.09 | | | |

- The frame barely depends on the view (1.91-2.07 ms) because most of the day frame's work does not. On High, the
  shadow map adds about 1,600 draws, 1,200 SetPass calls, and 2.4 M triangles a frame wherever the eye looks (the
  cascades are boxes around the view sphere, not the frustum), against the eyes' own 1,070 draws and 1.5 M triangles.
- The profiler's "Main Thread" equals the wall time, so the frame is set by the main thread or by what it waits for.
  FrameTimingManager is off in the game's player: it is a player build setting and cannot be enabled from a plugin.
  The benchmark therefore splits CPU and GPU by eye size: eye_quarter_px and eye_double_px.
- Night AO costs more than day AO (0.55 against 0.25 ms) because the night base draws none of the mod's passes. AO on
  adds the camera depth texture and the resolve, which by day the shadows already pay for.
- Rendering is deterministic: two pictures of the same setting in one run are identical except the clay thrower's
  animated panel (0.2-0.7 % of a picture). `tools/bench_compare.py` masks those pixels out and calls a change exact
  only when everything else is identical.

Round 1:
- The shadow map's casters are drawn sorted by material (SortingCriteria.CommonOpaque, which includes
  OptimizeStateChanges) instead of unsorted. In 3.8.0 the caster shader reads each draw's own material, so an unsorted
  list rebinds per draw (the 1,200 SetPass calls).
- Exact: the map is depth only, written with LEqual and no blending, so the order of the draws cannot change a texel.
- The benchmark adds casters_unsorted (the before, in the same run) and shadow_map_skipped (the caster draws skipped:
  the shadows' cost split into the map and the rest; its picture is not valid).
- The level's census counts the mod's casters by layer (the census and caster columns read 0 before: the level's
  renderers have Unity's shadowCastingMode off).

### 3.8.2: round 1's results, and the benchmark made reproducible
Round 1 measured (day, spawn_downrange; the other spots agree within about 0.05 ms):

| | ms | draw calls | SetPass |
|---|---|---|---|
| base (casters sorted) | 2.006 | 3108 | 828 |
| casters_unsorted (3.8.0's order) | 2.073 | 3134 | 1537 |
| shadow_map_skipped (no caster draws) | 1.884 | 1530 | 333 |
| foliage_normals_off | 1.864 | 2829 | 744 |
| shadow_off | 1.339 | 1240 | 246 |
| post_h3vr2 (no H3VR grading) | 1.792 | | |
| ao_on | 2.267 | | |
| eye_quarter_px / eye_double_px | 1.554 / 3.239 | | |

- The shadow map's own draws cost 0.12 ms, about 1,580 draws and 2.0 M triangles. Sorting halved its SetPass calls for
  about 0.05 ms. The map's per-draw CPU work is not where the shadows' cost goes.
- Of the shadows' 0.67 ms, 0.14 is the foliage normals pass, and about 0.41 is the resolve plus the camera depth texture
  and the pass's set-up. resolve_skipped now splits these.
- Doubling the pixels adds 1.2 ms; a quarter of them saves 0.45 ms. The frame is largely pixel-bound even on this card,
  so the full-screen passes come first.
- The sorted and unsorted pictures differed only on objects that moved during the run: shells and magazines rolling on
  the tables (they differ between base and base_again too), a small animated creature on the ground, and the Vendo screen.
- The benchmark now holds physics still (Physics.simulationMode Script) except in physics_running. Once per spot it
  saves a mask of everything that can move or settle between runs: what changes when the renderers of rigidbodies,
  animated objects, and everything not built by the level are hidden. bench_compare masks those pixels out across runs.
- The 85 extra draws per eye that round 1's run had in the three downrange views, in every setting including shadows
  off, are not from the sorting. The run's pictures differ there only where the pots settled differently. The new
  `_bench_visible.txt` lists the visible renderers by top-level object per spot, to find them.

### 3.8.3: the resolve's early-outs (bench switches until proven), and a proof stage
Round 2 (two runs, day, means over the spots):

| setting | run a | run b |
|---|---|---|
| base | 1.98 ms | 1.96 ms |
| resolve_skipped | 1.76 ms | 1.76 ms |
| shadow_map_skipped | 1.82 ms | 1.82 ms |
| foliage_normals_off | 1.83 ms | 1.83 ms |
| shadow_off | 1.32 ms | 1.32 ms |

That puts the resolve at about 0.22 ms, the map at 0.16, the foliage normals at 0.15, and the grading at 0.2.

Sorted against unsorted, the pictures still differed by 1/255 on a few hundred pixels outside the moving parts, and by
up to 54/255 on six pixels. The six are the shotgun's sling swivel on the table, which the game's own joint code
moves with physics held. The 1/255 pixels lie 9-120 pixels from the animated screens. Neither is a difference in the
shadow map.

The new proof stage settles each switch with its own sandwich: off, on, off again, five frames apart. Only what differs
between the two "off" pictures counts as moving.

Resolve shader, now one shared program and two passes:
- `_F45ResolveOpt.x`: no write where the factor is exactly 1.0. This is exact by construction: the multiply blend by
  1.0 changes nothing, in any rounding mode.
- `_F45ResolveOpt.y`: beyond the shadow distance with AO off, return exactly 1 before rebuilding the normal and before
  PCF. The value it replaces is (a + s) / (a + s), which the GPU may compute as 0.99999994. So this switch is exact
  only if the proof stage shows identical pictures.
- Pass 1: drawn with the camera's MSAA depth bound read-only and the triangle at a fixed depth (the shadow distance with
  AO off, else just short of the far plane), with ZTest Greater. Pixels behind it fail the depth test before shading.
  At MSAA silhouettes against the sky, the sky samples are then not multiplied where pass 0 multiplied every sample, so
  this one is expected to change edge pixels. The proof stage will say.
- All three switches are off by default, so the shipped picture is 3.8.2's until each is proven.

The benchmark now:
- holds physics still from the moment the level is built, so props and items stay at their authored and spawned poses;
- builds the dynamic mask only from animated renderers and world-space canvases;
- writes `_bench_proof.csv`;
- counts canvas elements in `_bench_visible.txt`. The extra downrange draws between loads were not among the visible
  renderers of the two runs, so canvases (the clay thrower's panel, the Vendo) are the next suspects.

### 3.8.4: the early-outs measured and removed; where the pixel cost is
Round 3 (two runs, day, means over the seven spots):

| setting | full size | a quarter of the pixels |
|---|---|---|
| base | 1.98 ms | 1.41 ms |
| resolve_skipped | 1.77 ms | 1.42 ms |
| discard / far / depth reject / all three | 2.01 / 2.01 / 1.99 / 1.99 ms | - / 1.44 / 1.44-1.47 / 1.41-1.44 ms |
| foliage_normals_off | 1.85 ms | 1.39 ms |
| post_h3vr2 | 1.78 ms | 1.37 ms |
| shadow_off | 1.33 ms | 1.06 ms |

- None of the resolve's early-outs saves anything, not even the depth reject that stops shading on much of the screen.
  Leaving the resolve out saves 0.21 ms at full size and nothing at a quarter. The resolve's cost is therefore not its
  arithmetic but traffic proportional to pixels that the pass's existence causes: a full read and write of the 2x MSAA
  HDR color per eye under its multiply blend, and whatever native-render-pass split it forces.
- The same holds for the foliage normals (0.13 ms against 0.02) and the grading (0.20 against 0.04). The H3VR
  grading's volume also adds bloom: 26 render textures against 15 with H3VR2's post.
- Proofs:
  - resolve_far is not exact (571 pixels, up to 3/255).
  - The depth reject differed on 110,000-290,000 pixels: wrong as built.
  - The discard was exact.
  - All three are removed, and the resolve shader is back to 3.8.2's source. With the 3.8.3 bundle, `_F45ResolveOpt`
    is never set, so it reads 0 and the branches are off.
- Shipped: the casters sorted, as since 3.8.1. Its proof read identical at every spot but 1-2 pixels at 1/255 near
  moving parts. The discard, exact by construction, showed the same, so that is the proof's own floor.
- 3.8.4 adds a strict variant to every proof: only the level's own non-animated objects drawn, zero tolerance, no
  mask. It also logs one frame's render graph (RenderGraph.debugParams logging, reached by reflection) for base,
  shadow_off, post_h3vr2, ao_on, resolve_skipped, and foliage_normals_off, and puts the URP asset's and renderer's
  settings in the census.
- The benchmark's one exception line is the game's own at quit, in the Hub: VirtualRigidbody.OnDestroy, as in 3.8.1's
  self-test.

### 3.8.4 results and the end of the exact optimization work
Sorting the shadow casters is exact. Its proof (off, on, off again, five frames apart) read identical at all seven spots
in both runs in the strict variant: only the level's own non-animated objects, zero tolerance, no mask. With
everything drawn, it read identical except 1-3 pixels at 1/255 beside the moving parts at tables_behind. That is the
proof's own floor: the discard, exact by construction, showed the same.

What the render graph log shows (one frame per setting at the spawn; RenderGraph.debugParams logFrameInformation and
logResources):
- Each eye renders into a 2x MSAA LDR target (_CameraTargetAttachment, R8G8B8A8_SRGB, 34 MB) with a D32S8 2x MSAA depth
  (69 MB). The game's head camera has HDR off.
- The mod's passes add per eye:
  - the depth copy (_CameraDepthTexture, R32, 17 MB). The game alone does not make one; URP copies after the opaques
    because the pass asks for the depth (ConfigureInput);
  - the foliage normals (RGBA16F, 34 MB). Their own depth buffer is memoryless: 0 MB, never stored;
  - the resolve's read-write of the MSAA color.
- The H3VR grading adds its target (R8G8B8A8_SRGB, 17 MB) and the volume's bloom chain: 5 levels down and up from half
  size, 11 textures. That is why post_h3vr2 has 15 render textures against base's 26.
- In this player the log lists resources and their lifetimes but not the native render passes or their merges.

The one experiment that would have let RenderGraph merge the resolve into the native pass of the sky and the
transparents (3.8.3's depth reject: the camera depth declared on the resolve) saved nothing. So no structural saving is
supported by the evidence, and none is built.

One exact candidate stays unbuilt and unproven: sampling the MSAA depth attachment directly (the farthest of the two
samples, as URP's copy keeps it) instead of the copy. It saves the copy, a 69 MB read and a 17 MB write per eye, but
every depth read in the resolve and AO then reads two samples. The net is unknown, perhaps ±0.05 ms here.

Final table (day, 2 x 2016x2240, MSAA 2, RTX 5090, means over the seven spots, runs r4a / r4b):

| setting | frame | at a quarter of the pixels | what it isolates |
|---|---|---|---|
| base (High, AO off, H3VR grading) | 1.98 ms | 1.41 ms | |
| shadow_off (Turbo Potato) | 1.32 / 1.30 ms | 1.06 ms | all shadow work: 0.66 ms |
| shadow_map_skipped | 1.82 ms (r2) | | the map's draws: 0.16 ms |
| foliage_normals_off | 1.85 / 1.84 ms | 1.39 ms | the normals pass: 0.13 ms |
| resolve_skipped | 1.76 ms | 1.42 ms | the resolve: 0.21 ms, all pixel traffic |
| post_h3vr2 | 1.78 / 1.77 ms | 1.37 ms | H3VR grading and bloom: 0.20 ms |
| ao_on | 2.23 / 2.21 ms | 1.45 ms | AO: 0.24 ms |
| casters_unsorted (3.8.0) | 2.02 / 2.01 ms | | sorting: -0.04 ms, the one exact saving |

Night: base 1.26 ms; AO on 1.83 ms (it adds the depth copy and the resolve too).

Exactly recovered: 0.04 ms (2 %), and the SetPass calls halved (1,380 to 670). The rest of the mod's cost is what it
draws.

The benchmark stays a tool:
- `-f45-bench` with `-f45-bench-configs`, `-f45-bench-spots`, `-f45-bench-quarter`, `-f45-bench-eye`, and
  `-f45-bench-proof`;
- `tools/bench_compare.py` for comparisons across runs and within one run.

### For the user to decide (not exact; none built)
Gains are measured or estimated on the RTX 5090. On a mid-range card (RX 5700 XT, RX 580 class) the pixel-bound parts
take about 5-10 x as long. Each would be offered as a new step on the Friendly 45 page, off by default.

| change | what changes in the picture | gain here | mid-range (estimate) |
|---|---|---|---|
| Shadow resolve at half resolution, depth-aware upsample | shadow edges slightly softer; thin leaf shadows a little blurred | about 0.15 ms of the resolve's 0.21 | 0.8-1.5 ms |
| Foliage normals at half resolution | at needle edges the depth normal is used more often (a few more light or dark needle pixels) | about 0.09 ms of 0.13 | 0.5-0.9 ms |
| H3VR bloom starting at a quarter instead of half size | the glow around bright sky and screens slightly wider and softer | about 0.05-0.08 ms | 0.3-0.6 ms |
| H3VR grading through URP's own color lookup (a 3D LUT baked from it) | colors differ by the LUT's interpolation, about 1/255; saves one full-screen pass | about 0.05-0.1 ms | 0.3-0.7 ms |
| Shadow casters one LOD lower in the far cascade | the shapes of distant tree shadows a little coarser | about 0.05 ms (part of the map's 0.16) | 0.2-0.4 ms |
| (already offered) Shadow Medium / Turbo Potato | one cascade to 80 m / no sun shadows | 0.06 / 0.66 ms | 0.3-0.6 / 3-6 ms |

### 3.8.5: the settings-step check by night
By night, 3.8.4's check compared AO and the grading from 60 m above the range, a picture that is black at night (0.13 %
of its pixels above 0), so neither showed a difference. The night is lit only near the Vendo and its lamp. Changes:
- By night, the AO and Post Processing rows are shot there, framed as the night's own Vendo picture frames it. By day
  they keep the overview.
- Both rows take a picture at one value, one at the other, and one at the first again. What differs between the two
  pictures of the same value (the Vendo's screen, the creature) is left out.
- A third pass criterion, for dark pictures: 0.5 % of the lit pixels (8/255 or more) changing by at least 5 % of their
  level.
- The texture memory line now gives the level's own textures as they are at each value (each mip level's size for its
  format). 3.8.4 printed the build-time total in every row.

### 3.8.6: no AO by night
- 3.8.5's night check, shot at the Vendo and its lamp's pool (the night's only light), measured AO on against off at
  0.00/255 mean change, no pixel over 4/255, and 0.63 % of the lit pixels changing by 5 % (all by 1/255). AO's passes,
  with the depth copy and resolve that only AO brings in by night, cost 0.55 ms.
- H3VR's night scene has the same AO volume as its day (Post_AO_Default, off unless the option is on) and the same
  forward rendering, where AO multiplies all the light. Its night is lit by one spot light (range 5.5 m) over an ambient
  of about 0.004. There is no reason to expect H3VR's AO to show more there. Ours is the same effect, measured right by
  day (check: crevice 0.81, open ground 1.00), so ours is not too weak near the lamp: the darkness leaves nothing to
  darken.
- So by night the AO passes are skipped. The option stays and works in the day level. The log says once that AO is not
  drawn by night.
- The self-test checks that nothing is drawn by night, and the settings-step check no longer compares the AO row by
  night.
- That check's third criterion (dark pictures) now counts only visible changes: at least 2/255 and at least 5 % of the
  pixel's level, on 0.5 % of the lit pixels.

## Revision 4.0 (plugin 4.0.0, extractor 2.10.0, cache format 7 unchanged, a 3.8 cache is kept)

Packaged for players: one zip for RETUBED's Mods page, and the plugin makes its own cache. Nothing about the levels'
look or behavior changed. Players' text is in `README.md`, developers' in `docs\DEVELOPING.md`.

### Where the cache lives

- `BepInEx\cache\Friendly45Range` (BepInEx's `Paths.CachePath`, the folder BepInEx means for data a plugin can make
  again), or `General.CachePath` when set. Not in the plugin's folder: the Mods page replaces that folder on an update,
  deletes it on uninstall, and moves it into `BepInEx\disabled` when the mod is turned off. RETUBED itself only
  replaces `BepInEx\core` and the Doorstop files (`recomp\release\mods.py`, `unpack`).
- A 3.x cache in `<plugin folder>\cache` or `plugins\Friendly45Range\cache` is moved there at start (one log line).
  The Mods page deletes a hand-installed folder before the new DLL runs, so that move only happens for a copy updated
  by hand: `install.py --move-cache` moves it beforehand.
- `General.CachePath` pointing at a folder with other files in it is never replaced or deleted (`CacheStore.IsOurs`).

### The first start (`src\FirstRun.cs`)

- `Awake` checks the cache as before (`CacheStore.Check`: manifest complete, format 7, extractor 2.9.0 or later, every
  listed file there with its size). Good: the levels come on at once, as in 3.8.
- Otherwise a coroutine takes `<cache>.lock` (a file held open with `FileShare.None`: released by the system when the
  game ends, so no stale lock), deletes leftovers (`<cache>.new-*`, `<cache>.old`), and starts
  `<RETUBED>\app\python\python.exe -E -s -B -u -X utf8 tools\extract_friendly45.py --out <cache>.new-<pid> --progress
  --no-previews --no-lock --parent-pid <game>` at below-normal priority. `-E -s` keep the player's own Python setup
  (PYTHON* variables, user site-packages) out. The game is `<RETUBED>\recompdata\game\RETUBED.exe`
  (`Paths.GameRootPath`), so Python is two folders up in `app\python`.
- Its output is read on two threads. Lines starting `@@F45 ` are for the player: `say`, `warn`, `stage <from> <to>
  <seconds> <name>`, `fail <reason>`, `done <seconds>`. `ProgressRelay` turns stages into a progress line at most every
  2 s, at least every 10 s, the percent interpolated over the stage's usual length and capped short of its end. Other
  lines go only to the extractor's own `extract_log.txt`.
- Success: `CacheStore.Commit` renames the old cache to `.old`, the new folder to the cache, deletes `.old`. The cache
  is read on a worker thread (no Unity calls in `LoadCache`), then `Plugin.Activate` patches and registers on the main
  thread.
- Failure (no Python, no extractor, H3VR not found, an error, too little disk space): one `LogError` line that says what
  to do, the extractor's log kept as `<cache>.extract_log.txt`, nothing patched. Exit codes are listed in the
  extractor's docstring.
- A second game finds the lock taken, says so once, waits, then loads the finished cache. The extractor watches the
  game's process (`--parent-pid`, `WaitForSingleObject`) and ends itself with it. The plugin also kills it on quit.

### Registering after start-up

`ContentLoadManager.InitializationComplete` runs a handler at once when the content system is already up, so
`Registration.Hook` from `Activate` registers the two `SceneDef`s in the same session. `SandboxPanel.Awake` builds its
grid only once, so `Registration.AddToOpenPanels` adds the two grid items to a panel that is already there, the way
its `Awake` does (its own prefab and container, then `SetScene`), skipping levels already listed. A panel built later
lists them by itself. When that fails, the log says the levels appear the next time the Hub loads. Unverified in the
game so far.

### Finding H3VR (`tools\f45x\source.py`, `find_install`)

`General.H3VRPath` (`--h3vr`), then Steam: `SteamPath` (HKCU), `InstallPath` (HKLM, WOW6432Node, then the plain key),
each library in `steamapps\libraryfolders.vdf` (both formats, read by a small KeyValues parser, the library listing
app 450540 first), `appmanifest_450540.acf`'s `installdir` in each library, then `common\H3VR`, and
`C:\Program Files (x86)\Steam` as the last guess. A folder counts with `h3vr_Data\globalgamemanagers` and
`sharedassets0.assets`. `identify` then needs
both scenes in the build's scene list and their level files. A wrong `H3VRPath` is logged and Steam is searched anyway.
Each step is a `say` line. `-f45-no-steam` on the game's command line skips Steam (for testing "not found").

### The release build and the zip

- `build.py --release` defines `RELEASE` and leaves out `src\Autotest*.cs` (305 KB instead of 622 KB). The two calls
  into the self-test (`Plugin.Activate`, `Patches.AfterGridSetScene`) are under `#if !RELEASE`. Fields only the
  self-test sets carry a `CS0649` pragma.
- `src\AssemblyInfo.cs`: description and author (`TimBuckrue`) for the Mods page. `modman.read_dll` on the built DLL:
  `first_game` false (no type reference into `FistVR`, whose name appears only in comments).
- `package.py`: `manifest.json` (name `Friendly_45_Range`, version, and description, with no website while the
  repository is private), the DLL, the bundle, the README, the extractor. Fixed entry order, dates, and permissions, so the same files
  give the same zip. It refuses a DLL older than any `src\*.cs`, without the version, or with `Autotest` in it.

### Verified offline

- `tools\tests`: finding H3VR on made-up PCs (17 cases), cache states and the lock, quoting, and the relay in .NET
  (34 checks), the extractor on RETUBED 0.2.13's Python (imports, not found, wrong folder, lock, stopping with its
  parent), the zip installed with `modman.install` (name, version, author, no problems, replaces a hand-installed
  copy).
- A full first start outside the game (`ConvertTest.cs`, the plugin's own classes) on RETUBED 0.2.13's Python over a
  migrated old cache: 1 min 21 s on the RTX 5090 desktop, 39 progress lines, 821 MB, no leftovers. The next start
  takes the cache at once.

## Revision 4.1 (plugin 4.1.0, extractor and cache unchanged, shader bundle unchanged)

### Texture Quality is RETUBED's

RETUBED 0.2.13 added Texture Quality (Eighth Res to Full Res) to its own Recomp Graphics page, and from 0.2.14 every
install has it. It moves the offset of one texture mipmap limit group, `RecompWorld`, and never the global limit. The
mod's own Texture Quality row and its config entry are gone. The orphaned-entry clean-up of 3.8 drops the entry from a
player's file with its one log line. The mod's own mip skipping (`Assets.UsableSkip`) is gone too.

- `src\WorldTextures.cs`: at start, `TextureMipmapLimitGroups.HasGroup("RecompWorld")`, with one log line either way.
  A world texture is made with `new Texture2D(w, h, format, mips, linear, false, new MipmapLimitDescriptor(true,
  "RecompWorld"))` (Unity 6000.3, checked by compiling against the game's assemblies). Without the group, or when Unity
  throws on it, every texture is made as before, at full resolution, with one log line.
- World textures, by RETUBED's own rule (`recomp\player\mipgroups.py`): a material of the level uses it, it has more
  than one mip, its largest side is over 256 px, its name does not say reticle, noise, or lut, and it is not a sprite
  atlas. With the 3.8 cache: 137 of 146. Kept at full size: the thrower panel's 9-slice atlas and its two logo buttons,
  the four particle textures (`smokey` and three small ones), and `SimpleTown`, which has one mip.
- Unity re-uploads a script-made texture when its limit changes only while the texture keeps a readable CPU copy (the
  `Texture2D` constructor's documentation), which would be about 515 MB more memory here. The level's textures stay not
  readable, as before. `LevelBuilder.Update` reads the group's offset twice a second and, when it changed, makes the
  137 world textures again from the cache, each uploaded at the new limit, and points the level's materials at them
  (3.0's rebuild, now for the world textures only). The protected ones are never replaced.
- At Full Res (offset 0) the textures are the same as 4.0's: the same data, the same size, the same sampler settings.

What changes against 3.8's own row, step by step (the level's own texture memory, computed from the cache):

| Step | 3.8's row (every texture) | 4.1 (world textures + kept) |
| --- | --- | --- |
| Full Res | 491 MB | 486 + 5 = 491 MB |
| Half Res | 123 MB | 122 + 5 = 126 MB |
| Quarter Res | 31 MB | 30 + 5 = 35 MB |
| Eighth Res | 8 MB | 8 + 5 = 13 MB |

The world surfaces look as they did at each step. 3.8's row also halved the panel's atlas and buttons. The panel's
sprites are cut from them in full-size pixels (the largest is 655 x 653 in a 1024 atlas), so below Full Res, by the
code, they fell outside the halved atlas, and after a change in the level they pointed at destroyed textures. 4.1
keeps them sharp. The particle sheets were halved by the old row and keep their size now.

### Self-test

- The settings-name check and the page check drop the texture row (three rows). A bound `TextureQuality` entry fails.
- Texture Quality is driven through the group, offset 0 to 3 on its start value, as RETUBED does it. RETUBED writes the
  group every frame while the player's own setting is not Full Res, so the test drives it only from Full Res and logs
  why otherwise. Each step: the close view as before (a real step), and a check that the world textures' uploaded size
  (from `Texture.activeMipmapLimit`) is 0.15 to 0.35 of the step before, that the largest protected texture is the same
  object at the same size with limit 0, and that the start offset comes back. Unity's own count
  (`Profiler.GetRuntimeMemorySizeLong`) is logged beside it.
- The game-state check includes the group's offset (the mod never writes it).
- The benchmark's `tex_*` rows set the group, and are left out with a log line when it cannot be driven.
- Two checks predating 4.1 expected the Surface shadow normals, which stopped being the default in 3.8.10. They now set
  `Graphics.ShadowNormals = Surface` for their two pictures and put the value back. The lamp check expected H3VR's
  height and aim. Since 3.8.14 the lamp hangs from the Vendo (`LevelBuilder.LampFromVendo`, `LampAimFromVendo`), and the
  check compares with those, keeping H3VR's type, range, cone, color, and brightness.

## Revision 4.2 (plugin 4.2.0, extractor and cache unchanged: no re-extract; shader bundle unchanged, its file renamed)

### The Thing Flinger in the Vendo (`src\VendoFlinger.cs`, `src\AutotestVendo.cs`)

"Thing Flinger" is the DisplayName of H3VR's `ThingFlinger` FVRObject (cache `props[].displayName`), the same object as
the clay thrower the levels already rebuild (2.8). The cache holds everything it needs (its body, meshes, materials,
textures, panel, fonts, sounds) and the small clay pigeon (body, shards, breakables, effects, sounds), so the extractor
is unchanged and nobody converts again. H3VR's own spawner icon is not used: the Vendo draws its items differently.

- **Listing.** H3VR2's Vendo lists `ItemSpawnerDef` properties of `ItemDef`s by `ItemSpawnerFolder` (ItemDb, built on
  `ContentLoadManager.InitializationComplete`; `ItemSpawnerFolderProvider.Initialize` reads it when the Vendo's app first
  opens). `Registration.Register` now also calls `VendoFlinger.Register`: a runtime `ItemDef`
  (`extref://friendly45.retubed/Item/ThingFlinger`, 5 kg, the thrower's mesh bounds) with an `ItemSpawnerDef` ("Thing
  Flinger", Misc, folder `Props/Target`, the folder of the game's Target Stand Plate Rack; `Props` if that folder is
  missing). Its prefab, icon, and sprite are empty `InternalReference`s (the game cannot make one at runtime; an empty
  one reads as "none"). ItemDb is rebuilt (`RegenerateDb`, by reflection) when it was built before this ran. Only after
  `Plugin.Activate`, so with no H3VR or no cache the entry never appears. In the Hub and other resource modes the Vendo
  shows it only when unlocked, which it never is (`ShouldItemBeVisible`), so it is a sandbox entry.
- **Spawning.** Harmony prefixes on `Items.SpawnItemAsync` and `Items.SpawnItem` answer this ItemDef only: the async one
  returns an `AwaitableCompletionSource<GameObject>` that completes when the thrower is built. In this mod's levels the
  level's builder makes it. Elsewhere a `LevelBuilder` in kit mode (`KitMode`, not `Current`; `LevelBuilder.Active` is
  `Current ?? Kit`) is put in the active scene and loads only the thrower's and the small clay pigeon's parts: 11 textures
  (30 MB, read on a worker thread), 3 materials, 28 meshes read one by one from `meshes.bin`, 8 sounds, 3 effects, and
  the grips for the clay pigeons (`F45Grips.Setup` with `expect`). The kit is destroyed with its scene, with everything it
  made; it touches nothing of the scene (no strip, fade, lighting, bullet box, shading, or post-processing; its
  `OnDestroy` only destroys what it made). The thrower is built by the same `BuildSet`/`AttachFlinger`/`FlingerPanel` as
  the level's, so it looks and behaves the same; the panel's fonts are now made once per builder and shared. It is not
  switched on (`m_isSwitchedOn` dropped) and comes loaded with the small clay pigeon, since H3VR2 has no clay pigeons:
  START works at once, and SCAN OBJECT still takes whatever lies on the tray. Effects, sounds, shards, blasts
  (`Explosions`), and the distance-grab fix use `LevelBuilder.Active`, so they work in the kit as in the levels.
- **Placing.** Spawned at a Vendo (its `SpawnPosition` within 1 m of the asked point), it faces the Vendo's facing (the
  panel toward the player at the Vendo, the throws away from it), steps forward from the spawn point until it clears the
  Vendo's colliders seen from above by 15 cm, and stands on the highest solid, still surface below (not the Vendo, the
  player, a loose item, or itself). Elsewhere it stands upright where asked.
- **Deleting and saving (chosen).** It is not one of the game's items (no `SerializableObjectRoot`), so vault scene saves
  skip it and a save made with one loads the same with or without the mod, and the RecyclR does not take it. The wrist
  menu's Clear Everything (`Items.ClearUnequippedItems`, postfix) removes every Thing Flinger no hand holds, as it removes
  the game's items. In this mod's levels the trash bin takes it, as any prop. Grabbing and throwing are the level
  thrower's (free hold).
- **Icon.** The Vendo's pictures are 1024 x 512 orthographic views of the item lying on a gray ground (134, 134, 132)
  with a soft shadow below and to the right (read from the game's own sprites). `VendoFlinger.MakeIcon` draws the thrower
  the same way the first time the Vendo shows the entry (`ItemSpawnerItem.SetItem` and the item page's `SetItemInternal`,
  postfixes; the fallback icon until then): a thrower built 6 km below the level on an unnamed layer, lit by its own
  light-probe values (`LightProbeUsage.CustomProvided`) so it looks the same in every level, an orthographic camera with
  no post-processing, then the gray ground, grain, and shadow added on the CPU. It is kept as `vendo_thing_flinger.png`
  in the cache folder (a new cache draws it again) and loaded at the next start. A scene's directional light still adds
  to the first drawing.

### The name (F45-Redux)

The mod is F45-Redux from 4.2 on. The levels keep H3VR's names, "Friendly 45 Range" and "Spooky 45 Range".

| What | Up to 4.1 | 4.2 |
| --- | --- | --- |
| Plugin name (Mods page, log source) | Friendly 45 Range | F45-Redux |
| Plugin GUID, config file | `retubed.mods.friendly45range` | `retubed.mods.f45redux` |
| DLL | `Friendly45Range.dll` | `F45Redux.dll` |
| Zip, manifest name, install folder | `H3VR2-Friendly_45_Range-<version>.zip`, `Friendly_45_Range`, `plugins\H3VR2-Friendly_45_Range` | `H3VR2-F45_Redux-<version>.zip`, `F45-Redux`, `plugins\H3VR2-F45-Redux` |
| Shader bundle file | `friendly45_shaders.bundle` | `f45redux_shaders.bundle` (the same bytes) |
| Extractor | `tools\extract_friendly45.py` | `tools\extract_f45.py` |
| Cache | `BepInEx\cache\Friendly45Range` | `BepInEx\cache\F45Redux` |
| Config section | `[Friendly 45 Settings]` | `[F45-Redux Settings]` |
| Configure page | "Friendly 45" (key `friendly45`) | "F45-Redux" (key `f45redux`) |
| Namespace | `Friendly45Range` | `F45Redux` |
| Developer log prefix | `[Friendly45]` | `[F45]` |

The zip's name part has an underscore: RETUBED's mod manager reads the zip's name as Author-Name-Version
(`THUNDERSTORE_NAME` in `recomp\release\modman.py`), so `H3VR2-F45-Redux-4.2.0` would not parse. The manifest's name
has the hyphen: the Mods page shows it with underscores as spaces (`_display`) in the row and in the install and
remove lines, and the folder is `key_from(author + "-" + manifest name)`. So no one name gives both "F45-Redux" on
the page and an underscore in the folder. The page wins: `plugins\H3VR2-F45-Redux`. The page title is 9
characters, shorter than "Friendly 45" (11) and the Recomp pages' titles (6 to 27).

Kept on purpose: the scene guids (MD5 of the old GUID and the variant: the vault matches scene saves by them), the
content module `friendly45.retubed` with its RefIds and def names, the shader names `Hidden/Friendly45/*` and the
editor project's `Assets/Friendly45` folder and `Friendly45.EditorTools` namespace (the bundle was built from them and
is not rebuilt), and the command-line flags (`-f45-*`). The bundle builder now writes `f45redux_shaders.bundle`.

What players have under the old name carries over (`src\Rename.cs`, tested in `SetupTest.cs` and `test_convert.py`):

- **An old copy.** Its GUID differs, so BepInEx loads it beside F45-Redux and both would register the levels.
  `Plugin.Awake` looks for `Friendly45Range.dll` below `BepInEx\plugins`. BepInEx 5.4.23's `Chainloader.Start` sorts the
  plugins by GUID (a `SortedDictionary`, then `TopologicalSort`), so `retubed.mods.f45redux` loads first and the old
  one is not yet in `Chainloader.PluginInfos`: the file is what counts. The old GUID there is checked too. When one is
  there, F45-Redux binds nothing, writes one warning that names the folder and says to remove Friendly 45 Range on the
  Mods page, and stays off. It moves neither the old config nor the old cache, so the old copy keeps working.
- **The config file.** BepInEx makes the plugin's `ConfigFile` in `BaseUnityPlugin`'s constructor and reads the file
  named after the GUID if there is one. Nothing is bound before `Awake`, so `Awake` moves
  `retubed.mods.friendly45range.cfg` to the new name when the new file is not there (a copy when the move fails) and
  calls `Config.Reload`. One line.
- **The section.** After the reload, the values of `[Friendly 45 Settings]` are BepInEx's orphaned entries. They move to
  `[F45-Redux Settings]` before anything is bound, so the binds pick them up and the next save drops the old section.
  One line. A value the new section already has wins.
- **The cache.** In `FirstRun.Start`, with the new lock held and `General.CachePath` empty, `CacheStore.MoveRenamed`
  takes the old lock, deletes old leftovers (`.new-*`, `.old`), renames the folder, moves `.extract_log.txt`, and
  deletes the old `.lock`. Only when the new folder is missing or empty. One line. When the rename fails and the old
  cache is good, it is read where it is for this session.

### The night lamp check

4.1's night self-test failed "the Vendo lamp ... 273.0 mm off the Vendo's lamp point". The Vendo does not move. From
3.8.14 on, `MoveLampToVendo` hung the lamp 0.297 m in front of the Vendo, and then `PlaceVendo`'s older 3.3 step (a
non-directional light within the Vendo's footprint moves to its face plus 0.25 m, 0.57 m) pushed it straight forward by
0.273 m, along the Vendo's own facing. So the lamp has always hung on the Vendo's center line (0.000 m to the side) at
0.57 m, pointing as `LampAimFromVendo` says (the step moves it, never turns it); only the log line's "forward 0.297" and
the check's expectation were wrong. `LampFromVendo` is now (0, 1.863, 0.57) and the lamp skips the 3.3 step: the same
world position, now what the log and the check say.

## Revision 4.3: the building tile and the pots held by the body

### The sandbox panel while converting (`src\BuildingTile.cs`)
On a first start the conversion takes a minute or two, and until 4.2 the sandbox panel showed nothing of the mod. Now
`FirstRun.Start` begins a poll (every 0.5 s) that puts one tile into every `SandboxPanel` whose grid the panel's
`Awake` has filled: an instance of the panel's own `_sandboxGridItemPrefab` in its `_sandboxGridContainer` (so the size
and style are the other levels'), last in the grid, named `F45 building tile`. Its `Background` image gets a black
sprite, its title and description are empty, and a TextMeshPro text in the title's font, centered on the picture and
auto-sized, says "F45-Redux building," and "please wait..." on two lines. One tile: a level is one tile, and the
placeholder stands for the mod. It is not selectable: its `SandboxGridItem` (whose `OnClick` would call
`LoadSceneDefPage` with no level and fail in `SandboxPanelSceneDefPage.Load`) is destroyed, and every `Selectable`,
`EventTrigger`, event handler, raycast target, and collider in it is switched off. No `SceneDef` exists for it, so it is
in no content table, no vault scene, and no save. A panel built later (the Hub loaded again while converting) gets one by
the same poll. `FirstRun.Activate` removes every tile (switched off at once, destroyed at the end of the frame) right
before `Registration.AddToOpenPanels` adds the two levels, in the same frame, so a player at the panel sees the tile
turn into the two levels. `FirstRun.Fail` (H3VR not found, a failed conversion, anything else) removes it too, and the
error line is as before. Self-test: after a first start that converted, "the sandbox panel's placeholder tile was shown
while converting and the levels replaced it".

### The pots held by the body (`src\PotBodyGrip.cs`)
The owner could only ever grab the rims. Cause: since 3.3 the pots' "side" grab points were the bowl's hold moved to the
rim (palm point 24 to 25 mm in from the rim's outer edge and 55 to 56 mm below its top, then 15 mm up and 10 mm out from
the glove fit, the thumb over the rim). The game did choose them for a hand at the side: 4.2's self-test put the pot's
near side 30 mm in front of the palm at palm height and the game chose "F45 grip side 3" (small) and "side 4" (large),
with distance multipliers 0.506 and 0.346. The hand then pulled the pot up until the rim sat in it, so every grab, rim
or side, held the rim. Check "is held by its grab point" showed it only as "pose shown: False" next to the desktop rig's
1.48 m hold error, which every item there has, the game's own juice glass included.

Now the side grab points are on the body:
- The pose is the game's relaxed hand (`HandPose.Default`) laid on the outer wall: the palm into the wall, the thumb up
  along it, the fingers around the pot. The palm's bone centers sit 12 mm off the wall, and each finger and thumb joint
  is bent about the bone's own axis so the next joint sits 11 mm from it (proximal to distal; the fingers are fitted to
  the wall's radius at the top of the slide, where it is flattest). It is a `HandPoseAsset` made at runtime per pot size
  (`F45_ClayPotSmall_Body`, `F45_ClayPotLarge_Body`). The bowl's grab point is still borrowed, for its grip sound only.
- Each hand has its own 16 grab points around the pot (`F45 grip side R k`, `F45 grip side L k`, `allowHandedness`
  Right or Left), placed at that hand's hover point while it holds the pot, so the game's distance (from the hover point)
  is about 0 for a hand on the wall. No distance multiplier.
- They are `Edge` grab points along the wall's slant: the hold slides along the middle half of the wall
  (`AlignShapeOffset`), so the pot is held at the height the hand took it.
- The glove fit (`PotBodyGrip.Fit`) poses the worn glove's skin with the pose at the middle and both ends of the slide
  and moves the grips along the wall's normal, 10 mm in to 25 mm out, to the place nearest the wall where no skin is more
  than 1 mm in the clay.
- Offline (the game's scoring with the pose bones, the pots' profiles, and the hands' measured hover offsets): a hand in
  a body pose scores 0 mm for its grip, the neighbors 33 to 57 mm; the rim grips' own poses still choose the rim (37 mm,
  the nearest body grip 73 to 130 mm); a hand 15 mm off the wall, halfway between two grips, turned 20 degrees and
  tilted 15 degrees, low, middle, or high, chooses a body grip (4 to 33 mm) every time. The hand covers about 130 mm of
  the large pot's height and the thumb reaches over the small pot's rim at the top of its slide.
- A distance grab still takes the rim (the body grips are near-only, as the side grips were).

Self-test: new check "a hand closing on the side holds the body there, and a hand on the rim holds the rim (both
hands)" per pot size (6 side and 4 rim approaches per hand, as above; the side passes only on a body grip of that hand
held within 15 mm of the height it was taken). The exact-pose choice check skips grips of the other hand, and
"is held by its grab point" accepts the body pose.

### Hand pose files (`src\PoseFiles.cs`, `src\HandPoseFile.cs`)
The body pose can be replaced by a file, so it can be adjusted by hand without a new build: `ClayPotSmall_Body.json`
and `ClayPotLarge_Body.json` in `<BepInEx>\config\F45Redux\poses` (format 1: per hand the wrist's position and rotation
in the grab point's frame, as "hold", and each bone's local rotation, in the game's own convention; one hand only
gives the other by the game's mirror rule, HandAnimator's mirrored copy). The file is copied into the pose asset in
place, so a held pot changes on the next frame (GrabPoint.UpdateBlendedPose copies mainPose every frame). Files are
checked by write time 4 times a second, from F45Grips.Update, so only in the mod's levels. A bad file gives one warning
and changes nothing; a removed file brings the computed pose back. The computed pose stays the fallback, and the glove
fit (PotBodyGrip.Fit) keeps using it (Result.Computed), so the grab points do not move when a file changes and a file's
hold is relative to them as placed. (Changed in 4.3.0 after the self-test: the fit measures the pose in use, see "The
glove fit measured the wrong pose".) `-f45-dump-poses` writes the computed poses to `poses\builtin`. `PoseFiles` is
public (Folder, FileFor, Subjects, Counterpart: R k <-> L k) for other plugins to read. The frames: copy k of a hand
is copy 0 turned about the pot's axis (position and rotation), so a hold means the same on all 16 points of that hand
and no conversion by `madeFor.grabPoint` is needed; R k and L k have the same rotation and mirror-image positions
across the radial plane through copy k (measured offline for the large pot's copy 15 from the cache with a port of
Build's placement: 0.04 mm, 0 degrees), so the game's mirror rule turns a right hold into the right left hold. Offline: the format's reader and writer were checked
by a round trip of 25 poses (the relaxed hands and random ones), every bone within 0.00001 degrees, and the mirror rule
against the game's own relaxed hands (bones 1 to 25 equal; the palm bone differs by 1 degree in the game's data).
Only a run can show: the file applied in the level, the live change on a held pot, and the log lines.

Every other grip group takes a file too (`<PropId>_Rim.json` for a pot's rim, `<PropId>_Grip.json` for the other props,
`<light id>_Grip.json` for the flashlights; the list is in docs\DEVELOPING.md). Those groups borrow a game item's
pose asset, which other items share, so a file never changes it: the group's grab points (PoseFiles.Use, from
F45Grips.Attach and F45Light.AddGrip) get a pose asset of the mod's own filled from the file, and the borrowed one
comes back when the file goes. The self-test's "pose shown" accepts that asset (PoseFiles.IsFilePose). A one-hand
file's other hand is mirrored across the plane the borrowed asset's own hands use (HandPoseFile.MirrorAxisOf). Measured
offline from the content for the rims' `_Generic_ThinPlate`: its left hold is its right hold mirrored across the grab
point's local x-y plane (0.0 mm, the same rotation), not across the y-z plane of the game's default rule (157 mm off).
On the pot the rim grip's local z is the rim's tangent, so that plane is the pot's radial plane through the grab point,
and the y-z plane does not contain the pot's axis: a right hand made from a left one by the default rule sat on the
large pot's rim turned about (thumb inside, little finger outside, joints up to 149 mm from the mirror image).

## Revision 4.3: H3VR's flashlights (extractor 2.11.0, cache format 8: every cache is converted again once)

The owner's request: H3VR's flashlight attachments 1:1, held with a proper hand pose, switched as in H3VR, snapping to
the game's Picatinny rails like its own attachments. Code: `tools\f45x\lights.py`, `src\Lights.cs`,
`src\VendoLights.cs`, `src\AutotestLights.cs`. H3VR's classes were read for field names and behavior only (ILSpy, into
a scratch folder; nothing of it is in the repository).

### What H3VR has
Every prefab of H3VR's item bundles with a `Light`, or a script named like a light or laser, was listed
(`StreamingAssets\assets_resources_objectids_*`, 14 bundles, about 1.5 s each to open).

| H3VR object (ItemID, DisplayName) | Where | In scope? |
| --- | --- | --- |
| TacticalFlashlight, "Tactical Flashlight" | attachments bundle, `TacticalFlashLight` | yes |
| KlashLight, "KlashLight" | `KleshFlashLight` | yes |
| SureglowLight, "SureglowLight" | `SureGlowFlashLight` | yes |
| CompactFlashlight1, "CompactFlashlight1" | `CompactFlashlight1` | yes |
| CompactFlashlight2, "CompactFlashlight2" | `CompactFlashlight2` | yes |
| ScoutFlashlight, "Scout Flashlight" | `ScoutFlashLight` | yes |
| ANPEQ15, Perst3Laser | attachments bundle | no: a laser with an IR illuminator. Every light mode is LightIRContinuous, which H3VR's `IRLight` shows only through night vision. No visible light. |
| LAMMK23, "LAM MK23" | attachments bundle | no: visible laser and light, but its mount is `Bespoke_LAM` (80), the Mk23's frame. It fits no Picatinny rail, and H3VR2 has no Mk23. |
| MP5Fore_FlashLight, "MP5 Fore FlashLight" | smg bundle | no: an MP5 handguard (mount `MP5Foregrip`, 10), not a rail attachment |
| MicroTorch | attachments bundle | no: a flame torch on a rail (`Microtorch`: fire damage, no light) |
| LaserAttachment1 to 5 | attachments bundle | no: lasers only |
| UtilityFlashlight, "Utility Flashlight" | toytargetstools bundle (`FlashLight`, FistVR.Flashlight) | no: a handheld light, not an attachment |
| M3Carbine, HS10a | rifle and shotgun bundles | no: guns with a light built in |

The six share one layout (TagAttachmentFeature 7, mount `Picatinny` 0, mass 0.2 kg, drag 0.1, angular drag 0.05):
- the body meshes (Alloy/Core) and physics boxes (`Phys`), a trigger box `_Sensor` (FVRFireArmAttachmentSensor) under
  the origin, the origin on the rail with the light above it and pointing along +Z;
- `_Interface`, switched off in the prefab: a `LaserLightAttachment` (FVRFireArmAttachmentInterface) with four settings,
  Off, On Low, On Med, On High (LightMode 0, 1, 1, 1; intensity ranges 0.5-1, 1-3, 2-6; angle range 40 to 15 degrees;
  range 150 m), no laser, no colors, no zero distances; its `Light` and `LightParts`;
- `LightEffectRoot` (the LightParts, switched off): the spot light `AlloySplotLight` (color 4.5, 4.5, 4.5, intensity 1,
  range 150, angle 40, soft shadows, cookie `FlashLightCookie2`), a volumetric cone (`VolumetricLightMat`, Alloy additive,
  texture `VolTExtures`), and a lens glow (`Sparks`, Alloy additive on Unity's sphere, tint 1, 0.926, 0.618 times 2);
- `FlashlightFore` with a `Flashlight_Focus` (twisting it narrows the beam, ScrewRange 0 to 180 degrees);
- a `PoseOverride` (0, 0.0336, -0.031), turned 46.8 degrees about X, the same on all six.

What H3VR does (FistVR, read):
- `FVRFireArmAttachment.AttachToMount` switches `_Interface` on. `DetachFromMount` switches it off. The light's state
  lives in `LightParts`, which `DetachFromMount` does not touch. So a light keeps shining when it comes off the gun, and
  only a mounted light can be switched.
- `LaserLightAttachment.UpdateInteraction`, the hand holding the mounted light's interface: the upper face button in
  streamlined mode (B/Y), or touchpad up. Released before 0.6 s, `ToggleSavedSettingActive` switches between Off (setting
  0) and the saved setting (1, On Low, at first), with `LaserLightUI.AudEvent_Click` when turning on, `AudEvent_Clack`
  when turning off (both `TG_Generic_RockerSwitchClick`, volume 0.08, pitch 1.0 and 0.8, pool GenericClose). Held for
  0.6 s, it opens the `LaserLightUI` panel (resources.assets) to choose the setting. A/X or touchpad down detaches it into
  the hand.
- `FVRFireArmAttachmentInterface.OnAttach` and `OnDetach` play `Attachments_Attach` and `Attachments_Dettach` (volume 0.2,
  pitch 1.0 to 1.1, GenericClose).
- `UpdateFlashLightIntensityWidth`: angle and intensity are lerped by the focus (0 to 1), range from the setting. The
  light's color stays as stored.
- The light is registered with H3VR's AI manager as a spot light (Sosigs can notice it).
- H3VR's hands have no per-item finger poses. An item's PoseOverride only places the controller.

### What H3VR2 has (port\src, the game's content)
- Attachments are `Attachment` components next to `VirtualRigidbody`, `Interactable`, and `Throwable`. Each has attach
  points (shape, rail footprint `RailDimensions` along Z, compatible `MountTypeDef`s, a local point). `AttachmentMount`s
  on guns carry their mounts. Hovering, fitting (`TryFit`, rail slots every 1 cm), snapping on release
  (`Interactable_OnDrop` -> `TryAttach`), and detaching (Primary, A/X, on the held attachment) are the attachment's own.
  When attached, its body becomes part of the gun's `CompoundRigidbody`.
- Picatinny is `extref://footlong.base/1913Rail`. Rail mount transforms have +Y out of the rail: the M4A1's bottom rail
  is turned 180 degrees about Z. Optics, which sit above their origin, use the identity attach point. Lasers and grips,
  modeled hanging below it, turn theirs 180 degrees about Z. H3VR's lights sit above their origin, so theirs is the
  identity.
- The game's rail lasers (Laser_Nstar, OZLaser, and others): type LaserLight, `LaserAttachment` switches with Secondary
  (B/Y) while its grab point is held. A mounted LaserLight attachment's grab points are off for direct grabs
  (`GrabPointEnabledModifier`); the laser grab still takes it, and an `IAttachmentModifier.AllowDirectGrab` can allow
  one.
- H3VR2 has no flashlight attachment. Its lasers are the nearest items.
- Saving: `AttachmentMount.SaveState` stores each attached object's index in the saved set. An object without a
  `SerializableObjectRoot` is not in it (index -1), and restoring it returns nothing. Storing objects for the vault, the
  player, and the InVentO collects only `SerializableObjectRoot`s.
- URP (pipeline asset): additional lights per pixel (Forward+), additional-light shadows off, light cookies off.

### What is built
- **Extractor** (`lights.py`, after the props, about 3 s): the six prefabs as above, read with their type trees: the
  body renderers (in the root's space, the mod's mesh and material rules), the physics boxes and capsules, the sensor, the
  light, the LightParts renderers (the cone and the glow as unlit glow materials, the glow sphere as Unity's own sphere),
  the settings, the focus, the PoseOverride, the sounds (decoded with FMOD as the levels' sounds), and the cookie's
  brightness at 11 radii. Written under `lights\` (lights.json, meshes.bin, tex\, sfx\): 23 textures, 9 materials, 15
  meshes, 3 sounds, 15.3 MB. Kept apart from the levels' files, so a level loads none of it. `verify.py` checks it.
- **Plugin**: per scene, an `F45LightKit` loads the lights' parts the first time one is wanted and is destroyed with the
  scene, with everything it made. `F45LightKit.Build` makes a light with the game's own components in the order of its
  own attachments' prefabs: Rigidbody (H3VR's mass and drag), `VirtualRigidbody` (mass, and the item mass for recoil),
  `Interactable`, `Throwable` (distance grab on), `Attachment` (type LaserLight, one Rail attach point at the origin
  compatible with 1913Rail, footprint the body's Z extent, H3VR's sensor box as its mount trigger on the layer of the
  game's mount triggers), and `F45Light`. It spawns switched off, as in H3VR.
- **Holding**: one grab point with the hand pose of the game's Laser_Nstar (`_MainGrip`, both hands), its prefab held
  through the content system while the scene is up. It is placed on the light as it sits on the laser: the laser's grab
  point in its rail frame, moved with the bodies' centers, its height scaled with theirs. A mounted light can be grabbed
  directly (`AllowDirectGrab`), as H3VR's interface can. The laser grab works as for the game's lasers.
- **Switching**: `F45Light.Step` is H3VR's UpdateInteraction for the hand holding the mounted light's own grab point:
  Secondary (B/Y) released before 0.6 s switches between Off and the saved setting with the click or the clack. Holding it
  0.6 s does nothing but play the click, where H3VR opens its panel. Primary (A/X) detaches, by the game's own rule.
- **The light**: URP's spot with H3VR's color, intensity, range, and angle. The inner angle is fitted to H3VR's cookie: the
  cookie falls to half its center brightness at 0.911 of the cone's radius, so URP's falloff is made 0.5 there (inner
  35.2 degrees for 40). No shadows.
- **Vendo**: six ItemDefs (`extref://friendly45.retubed/Item/Light_<ItemID>`), type Attachment, H3VR's DisplayName, in
  the folders of the game's Laser_Nstar. Spawned through `Items.SpawnItemAsync`/`SpawnItem` prefixes, as the Thing
  Flinger. Icons as the Thing Flinger's 4.3 pictures (3:1 view, refit), kept as `vendo_light_<ItemID>.png`. Clear
  Everything removes the lights no hand holds, directly or on a held gun. Registered only after the cache loaded.
- **Saves (chosen)**: no SerializableObjectRoot, as the Thing Flinger. Vault saves skip a light. A gun saved with one
  attached loads without it, with or without the mod.

### Not 1:1, and why
- H3VR's settings panel (`LaserLightUI`, the 0.6 s press) is not rebuilt, so only Off and On Low can be chosen. It is a
  world-space panel of UnityEngine.UI objects in resources.assets, which keeps no type trees. Rebuilding it the Thing
  Flinger's way means reading Text, Image, and Button from raw bytes.
- The focus bezel (`Flashlight_Focus`) is not rebuilt. The beam stays at H3VR's start, the widest (40 degrees, the lower
  intensity). In H3VR2 a hand on any grab point holds the whole item, or the whole gun, so a twist cannot turn the bezel
  alone.
- No cookie and no shadows (URP's settings in the game). The cone's edge is fitted to the cookie, as above.
- Metal surfaces use the levels' rule (metal off, painted). The Scout's lens (Alloy, alpha-blended) is drawn opaque.
- The hand pose is the game laser's. H3VR has no finger poses to copy.
- A mounted light grabbed directly holds the gun there, as every grab of an attached part does in H3VR2. In H3VR the hand
  holds only the interface.
- The game's AI does not notice the light.
- Not saved in vault scenes (chosen). A grid keeps the stored object itself (`GridStorage.Store` deactivates it), but a
  grid that is saved and restored, as the InVentO's page when it is changed, remakes a gun without its light and a light
  not at all (read from the code, unproven in a run).
- In the mod's day level, where the sun's shadow falls, the beam is darkened with the rest of the picture, since the shadow
  pass multiplies the finished image. By night that pass is off.
- The click sounds play at H3VR's volume. Audio.EffectsVolume, which is for the levels' breaking sounds, is not applied.

### Cache and conversion
Extractor 2.11.0, cache format 8, plugin MinExtractor 2.11.0: a 4.2 cache counts as made by an older version, so
the first start of 4.3 converts again, once, while the game starts. The flashlights add about 3 s to the conversion
(4 s with their log line on this PC) and 15.3 MB to the cache. `test_convert.py` checks that a 4.2 cache is converted
again. A full first start outside the game (`test_convert.py` with `F45_FULL=1`, flashlights and wind mask included)
took 92 s on the RTX 5090 desktop.
Later in 4.3, extractor 2.11.1 and `MinExtractor` 2.11.1: the trees' mask at its real values, so a 2.11.0 cache is
converted once more ("The cache's mask" under "Revision 4.3: tree wind").

### The trees' wind mask, kept for later (the same re-conversion)
The owner asked to keep the trees' per-vertex wind data now, so a later release can add branch and needle wind without
converting again. H3VR's tree meshes carry vertex colors, and the NatureManufacture tree shaders read red as the wind
mask (about 0 in the lowest fifth of a tree, 0.45 at mid-height, 0.95 at the top). Until 4.2 the cache kept vertex
colors only for the ground.
- Extractor: every mesh of a renderer with a material on a `NatureManufacture Shaders/` shader keeps its vertex colors,
  all four channels as H3VR has them (the shaders may use the others for branch phase or flutter), in the ground's form
  (RGBA8, mesh flag 32). Its mesh entry says `"wind": true`. Those materials keep their `_Wind*` values (`wind` in the
  material record: `_WindPower`, `_WindPowerDirectionX`, `_WindPowerDirectionZ`, `_WindNoisePower`, `_WindNoiseSpeed`,
  `_WindColorMultiply`, `_WindVertexColorMainR`, `_WindVertexColorMainRNoiseB`, as each shader has them). 652 meshes,
  3,537,229 vertices, 14.1 MB more in meshes.bin (877.0 to 891.2 MB for the whole cache). The time it adds is within one
  second, inside the run-to-run spread of the day and night stages.
- Plugin: the colors are not put on the meshes. The game's Footlong Standard does read vertex color (the ground's
  `_VertexColorStrength`, at 0 in every other material). Whether 0 leaves the color out entirely is not proven, so
  `Assets.Mesh` skips the color channel of a mesh marked `wind`, and the trees are drawn as in 4.2.
- Checks: `test\run_cache_test.py` (the firs' LOD0 meshes: red 0.00 at the lowest 5 % of their vertices and 1.00 at the
  top 5 %, medians of 152 meshes) and two self-test checks in `-f45-autotest lights` (a Fir_03_Medium's mask from the
  cache, and that no mesh of Spooky 45 Range has colors unless its material is vertex-tinted). The day self-test's
  pictures cover that the trees look as before.

### Self-test (`-f45-autotest lights`, developer build)
In the Hub: the six lights converted, registered, listed by the Vendo's own folder provider in the Laser_Nstar folder.
In the game's Indoor Range: nothing made before a spawn, the Vendo shows them, six icons, each spawned through
`ItemSpawner.SpawnItem` (off, a game attachment on the 1913 rail, no SerializableObjectRoot), a tap on (the Light's
type, intensity, angle, range, and color against H3VR's stored values, the click), a tap off (the clack), a long press
that does not switch. Each light attached to the top handguard rail of a spawned M4A1 by `Attachment.TryAttach` (on the
rail line within 1 mm, aligned within 0.5 degrees, part of the gun's compound body, the attach event, its grip allowed
while mounted), switched while mounted, detached, still on. One held by the right hand (`ForceGrab`): its grab point and
the laser's pose. Clear Everything removes them. In Spooky 45 Range: one spawned there, a beam on the ground (pictures
`flashlight_off` and `flashlight_on`, the ground in the beam at least 4/255 brighter). Back in the Hub: nothing left.

### Only a run can confirm
The components built at run time behaving as the game's prefabs do (hover, snap, slide, detach, the compound body), the
borrowed grip's fit and feel on each light, the button path while holding a mounted light, the beam's look against
H3VR's, the glow materials, and the icons.

### After the owner's headset test (same 4.3.0, no new conversion)
The self-test passed 58 of 58. In the headset the owner found five things.
- **The folder's name.** The owner wants the lasers' folder called "Lasers and Lights". The Vendo's folder provider asks
  each folder for its name whenever it shows it (`ItemSpawnerFolderProvider.Directory.Name`: the folder's localized
  name when its `_localizedName` has a term, else its plain `_name`). The tree, the breadcrumbs, and the page titles all
  read that. So when the lights are registered, `VendoLights.RenameFolder` empties the term of the folder the game's
  Laser_Nstar is listed in and sets `_name` to "Lasers and Lights", on the asset in memory only. Its RefId, parent, and
  everything saves use are unchanged. It is put back if the lights are not registered after a content initialization.
- **A white ball at the lens.** H3VR's lens glow is Unity's sphere with `Sparks` (Alloy/Particles/Additive, no texture,
  `_TintColor` (1, 0.926, 0.618) doubled, additive, no rim or distance fade, keyword EFFECT_BUMP only), scaled to a
  26 x 26 x 17 mm ellipsoid that stands about 7 mm out of the lens. It is full strength in H3VR too. There H3VR's bloom
  and grading made it read as a glowing lens. Neither the game nor the mod's bundle has a shader for that, so the sphere
  is left out. The volumetric cone stays (its texture's alpha is 0.17 to 0.37, additive).
- **Switching.** The light now switches while any hand holds it, mounted or not, as the owner asks and as the game's own
  lasers do. Before, a hold carried through a snap onto a rail was missed until the light was taken again. The hand is
  found by its own grab: its grab point is the light's (the game re-grabs the gun's compound body with that same grab
  point when the light attaches), or, without one, it holds the light's Interactable. Holding the gun by its own grip
  does not switch the light, as for the game's lasers (`LaserAttachment` reads its own grab point only). H3VR itself
  switches only a mounted light (`FVRFireArmAttachment.DetachFromMount` switches the interface off).
- **The rail clicks.** The game plays the click in `Attachment.PlayIndexClickSound` (from `Attachment.Update`, when a
  held attachment's hover moves to another rail slot) through its `AudioProfileAttachment`'s `IndexClick`. The lights had
  no profile, so it was silent. The light kit makes a profile with only the game laser's IndexClick (read from
  Laser_Nstar's `_audioAttachment`) and gives it to each light's Attachment after its Start. Its Attach and Detach events
  are empty (Audio.PlaySound skips an empty event), so H3VR's attach and detach sounds stay the only ones.
- **The icons.** The game's laser pictures (Laser_Nstar, OZLaser, Bask, CTracer, NstarSlim sprites, 1024 x 512, read
  from their bundles) are straight side views, upright, the emitter end to the left, lit from above and the front left,
  on the gray ground with the shadow below right. The item fills about 83 % of the height, or the width when long. Ours
  were a three-quarter view from above. They are now drawn as the game's (camera on the item's -X side looking along +X,
  no pitch), with the same refit. The materials looked dark: the lights' metal parts were drawn 6 km under the level with
  `ReflectionProbeUsage.Off`, and metal without a reflection is nearly black. The icon now has its own small reflection
  probe (a gray studio cubemap, brighter above, with a soft highlight from the key light's side). The levels' "metal off"
  rule is also no longer applied to the lights (the Scout's two metal maps): a held light is metal like the game's guns.
  The pictures have a new file name, `vendo_light_<ItemID>_side.png`, and the first build's files are deleted.
- The hand poses are left for the pose tool. Each light has one ordinary `GrabPoint` named "F45 grip" with the game
  laser's `HandPoseAsset` in `mainPose`, which a pose file can replace.

Self-test additions: the folder's shown name and reference id, no lens sphere and a transparent cone, no pure-white
pixels around a switched-on light's head (a close picture in Spooky 45 Range), switching held in the hand, through a
snap onto a rail with the same hold, and after detaching into the hand, the index click while the held light slides
8 cm along a rail (a counter on `PlayIndexClickSound`, and the profile's events), and the icons' view and framing. The
game's laser pictures are written beside ours as `F45_game_icon_<item>.png`.

### A light built for another plugin (same 4.3.0)
The owner could not open a flashlight in the pose tool to fix its pose. The tool opens an item by loading its ItemDef's
prefab, and the lights' ItemDefs have an empty prefab reference (`VendoLights.MakeDef`): the Vendo's spawn is answered by
building them. `PoseFiles` now also has `Builds(string)`, `Build(string)`, and `Release(GameObject)`, by the item's
reference id. `Build` makes the light with `F45LightKit.Build` (live false, as an icon's model) once the scene's kit has
its parts and the borrowed pose (`F45LightKit.Ensure(false)`: the files are read off the main thread, as for a spawn,
and it returns null until then), at (0, -6000, 0). It then deactivates it before its Start runs (so no attachment hooks, no rail
sounds, not in `F45Lights.Live`, and the game's Throwable never registers for updates), switches the LightParts off,
makes the body kinematic without gravity or collisions, turns its colliders off, and moves it to the origin (inactive,
it is never drawn, and at 6 km a float step is 0.5 mm, too coarse for the tool's view). It lives in the kit's scene, so it
goes with the level, and `Release` destroys it. Its `F45 grip` joins the `<ItemID>_Grip` group through
`PoseFiles.Use`, so `FileFor` names `<ItemID>_Grip.json` and the pose shown is the file's, or the borrowed laser pose.
The Thing Flinger has no grab points, and the props' grips exist only on the levels' and the kit's own objects, which
`Subjects()` already lists, so nothing else is offered. Only a run can show the light opened in the tool in the Hub and
a saved file reaching the lights.

### The owner's poses built in (same 4.3.0)
The owner posed the pots and two lights with pose files and wants them as the defaults. The six files are in `poses\`
(`ClayPot{Small,Large}_Body`, `ClayPot{Small,Large}_Rim`, `TacticalFlashlight_Grip`, `KlashLight_Grip`), copied from the
owner's config folder with only the `notes` line dropped (every number as written). The owner's older
`ClayPotLarge_RimGrip.json` was never read by the mod and is not taken. `tools\build.py` checks every `poses\*.json` as
the plugin reads it and embeds it as the resource `poses/<name>.json`, both builds, so a new default is one more file
and a build. `PoseFiles.LoadBuiltIn` (from `Plugin.Activate`) reads them once and logs one line. For each name: a good
config file, else the built-in pose, else the computed (body) or borrowed pose. A built-in pose takes the file's path
exactly: `HandPoseFile.TryParse` with the group's mirror axis (the rims' files have the left hand only, the right made
across the local z plane, axis 2, as the owner's log showed), then `CopyInto` the same asset a file goes into (the body's
`Result.Asset`, a group's `Own`). The body grips' placement comes from `Result.Computed`, a separate copy made before
`Register`, in `PotBodyGrip.Fit` and `Reposition`, so it is the same with the built-in pose as it was with the owner's
file. `-f45-dump-poses` now writes each name's pose without a file (built in, else computed or borrowed) to
`poses\builtin`. Self-test: "the clay pots hold with their built-in hand poses" (grips stage) and "the Tactical
Flashlight and the KlashLight hold with their built-in hand poses, the other four with the game laser's" (lights run).
The held-light check now expects the light's own pose. Not proven until a run: the log line, the poses in the hand, and
whether the grip-choice check (hand at the side takes the body, at the rim the rim) still passes with the owner's body
and rim poses, since it places the hand from the pose in use. (Changed in the same 4.3.0, next paragraph: the fit now
measures the pose in use.)

**The glove fit measured the wrong pose (found by the self-test once its hands were real).** The grip stage's checks read
the glove between the game's Update and LateUpdate. Until the hands were fixed (`src\AutotestGrips.cs`: the game's
`HandTrackingDriver` put the controllers back at the device's empty pose every Update), the glove sat 1.48 m from the
pot at that moment, and "the drawn hand on a side grip stays out of the pot" read 0.0 mm ("nearest bone none"), a
false pass. With the hands placed, it read the small pot 3.9 mm (right: little proximal, inside the inner wall; left:
little distal, inside the outer wall) and the large pot 6.2 mm (right: little intermediate; left: little proximal;
inside the inner wall), against 3 mm. `PotBodyGrip.Fit` posed the glove with `Result.Computed` and moved the grips 10 mm
out ("deepest now 1.0 mm" and "0.4 mm"), while the hand drawn was the built-in pose. The fit now poses the glove with
the pose in use (`Result.Asset`: a config file's, else the built-in, else the computed), so the grips move until that
hand's skin is at most 1 mm in the clay. This moves the owner's posed hand out from the wall by however much more the
built-in pose needs than the computed one (the log line "moved N mm out" says how far; it was 10 before). The
alternative, keeping the hand where it was posed, is a change to the built-in files' little finger (proximal and
intermediate flexed away from the wall), for the owner to make with the pose tool. The fit still runs once per glove,
so a pose file changed while the level is up does not move the grips until the next level or glove.

### In the player's storage (same 4.3.0)
In the headset the owner found that the lights went into no pocket, quick belt slot, or inventory grid, and wants them
stored as the game's lasers are. The game stores only an item with a `Storable`: the hand takes `HoldingStorable` from
`Throwable.Storable`, a pocket asks `Storable.GetAllowPocket` and `GetPocketSize` (`Pocket.IsCompatible`), a grid
`GetGridSize`, and the B press `CanSpawnLock` and `CanHarness`. All read `Storable.Def`, which `Storable.Awake` takes
from the item's `SerializableObjectRoot`. The lights had no `Storable`, and have no `SerializableObjectRoot` on purpose.
`src\LightStorage.cs` (`F45LightStorage`) now gives each light the player has one:
- **Definition.** One stand-in ItemDef for all lights, never registered, no RefId, with a copy of every field of
  Laser_Nstar's `ItemStorableDef` and the laser's private `_viewAxis` (`GetGridFlatAxis` reads `Def.Item.ViewAxis`).
  `allowSpawnLock` is forced off. The laser's is off, so this changes nothing today, and it stays off if the game's ever
  changes: the spawn lock hands out a copy made through a save, and a light saves as nothing. Made again after each
  content initialization (`ContentLoadManager.InitializationComplete`) or when the laser's ItemDef changes.
- **Def set after Awake.** `Def` has a private setter, and `Awake` sets it to null without a `SerializableObjectRoot`.
  `F45LightKit.Build` adds the `Storable` while the light is still inactive and sets `Def` by reflection right after
  activating it, and `F45Light.Start` sets it again. If setting fails the `Storable` is destroyed: a compound body reads
  its children's `Def` without a null check (`Storable.CanSpawnLock`, `CanHarness`), so a gun with a bare one would throw.
- **Pocket picture.** `Storable.PocketOrigin` places the picture a pocket draws (`ProxyRendererCreator`,
  `usePocketOrigin`) and the item when it is taken out. The laser prefab's origin is read with its grab point, in the
  laser's rail frame (`PocketInMount`). Each light gets it at the same share of its own body's bounds as the laser's sits
  in the laser's bounds, turned as the laser's (the light's root is its rail frame). Until the laser's prefab is in, the
  light's bounds center, unturned, then placed when it arrives.
- **Switched on.** `Pocket.Internal_Store` and the grids deactivate the stored object, so a lit light goes dark in
  storage and shines again with its setting when taken out. The game's `LaserAttachment` does the same: its
  `laserEnabled` is kept and its `LineRenderer` stops with the object. A pocket's picture includes transparent renderers
  (`ignoreTransparent: false`), which would have drawn the light's cone. The laser's beam is a `LineRenderer`, which the
  picture never copies, so the LightParts object carries the game's `HideInProxyRenderer` and the cone is left out.
  Grids and the wrist menu already leave transparent parts out.
- **Mounted.** A gun carrying a light now asks the light's definition when it is holstered or spawn locked. It answers
  as with the laser on it: it can be holstered, and it cannot be spawn locked (a child that refuses the lock refuses it
  for the gun, `Storable.CanSpawnLock`). Before, a gun with a light could be spawn locked, and its copy came without the
  light.
- **Saves.** Unchanged. A pocket holding a light saves as empty (`Pocket.SaveState`: `SaveObjectState` finds no
  `SerializableObjectRoot` and returns null, with the game's warning "Could not serialize because no serializable objects
  were found!"), a grid cell with no contents, and `SaveSceneState` skips stored objects. A light stored when the level
  is left is destroyed from `FLSceneManager.BeforeSceneExit` (after the fade and after the player's state is saved), and
  its `Storable.OnDestroy` empties the pocket (`inStorage.Remove`). The first self-test run left one stored in the sling,
  and the game crashed natively as the Hub was activated. The cause is not proven, so the light now goes the way a loose
  light always went at a level change, a frame earlier, with the same result. Clear Everything keeps a light in one of the player's pockets or worn
  slots, as the game's items (`CompoundBodyUtility.IsPlayerWearingOrHoldingObject`).
- Icon models and the lights built for another plugin (`live` false) get no `Storable`.

The note from the sibling project that described this was right on the cause, the steps, and the save paths. One
detail was not: `Player.GetAllStoredItems` (about l.1772) does check `Def` for null; the unchecked reads are in
`Storable.CanSpawnLock` and `CanHarness` only.

Self-test (`-f45-autotest lights`, `src\AutotestLightStorage.cs`): the game's Laser_Nstar spawned as the control and its
pocket origin compared with the one read from its prefab, then for each of the six lights: its definition against the
laser's, no spawn lock, not a saved object, the origin within its bounds and turned as the laser's; switched on, held,
let go, and stored in the player's pocket (the rifle sling), found there, dark, its picture without the cone and its
center at the same share of its size as the laser's picture; a save of the player, of the light alone, and of the scene
holding no saved object of `friendly45.retubed`; taken out by the hand by its grip, shining again; on the M4A1's rail, the gun's
storage answers equal to the gun with the laser on it; the gun holstered with the light on, dark, saved as the gun
only, taken out with the light still mounted and shining. A quick belt slot (a belt of the game's put into the player's
belt slot, its pocket that takes the laser) and a storage grid (one of the level's, else a backpack of the game's) are
tried when the content has them, and the log says which. In Spooky 45 Range the light is left in the pocket, and in the
Hub the pocket is empty with no picture left. Only the headset can show the pocket pictures, the feel of storing and
taking out, and a belt the player chose.

First run (102 passed, 10 failed, then the native crash above). Both failures were in the test:
- The rifle sling draws no picture that can be seen. `Pocket.CreateProxyRenderer` gives a pocket without
  `scaleToFitInPocket` and with `showContents` off the target scale 0, so every picture, the laser's too, shrinks to under
  a millimeter, and a share of a size near zero is noise. The cone was left out of every picture (`HideInProxyRenderer`
  works: `ProxyRendererCreator.IsParentHidden` checks each renderer and its parents up to the root). Placement is now
  compared only where the laser's picture is shown, and the quick belt check uses the belt the player already wears, with
  the laser's picture there as its control.
- The Tactical Flashlight, the light the hand stage held, was let go while it hovered the rail it had slid along, and the
  game mounts a held attachment let go over a rail (`Attachment.Interactable_OnDrop`). The storage stage then stored the
  light's own `Storable`, and `IStorage.ObjectStorage.StoreObject` stores a compound child's whole body, the gun. A player
  cannot do that: a hand holding a mounted light holds the gun's compound body and stores its `Storable`, as with the
  laser. The stage now takes such a light off first, and a new check runs the player's sequence: mounted, grabbed by its
  grip, taken off into the hand, carried off the rail, let go over the pocket, saved, taken out.

Second run (114 passed, 8 failed, no crash; the stored light was removed as the level was left). Both again in the test:
- The guard took the Tactical Flashlight off the rail but left it lying on it. The pocket check then grabbed it there and
  let it go, and the drop mounted it again. The new sequence check did not run at all: it took the gun's Rigidbody before
  the guard, while the light made the gun a compound body, which has no Rigidbody of its own. Lights taken off are now
  moved away from the rail, the gun's body is read after that, every light is moved off the rail after its gun check, and
  each light's checks start with one named check that fails alone if the light is attached or part of a compound body.
- In the worn belt's Pocket_Medium_L3 three lights' pictures sat turned 180 degrees about the pocket's up against the
  laser's, and two 90 degrees (inside the old 0.1 limit by luck). All six lights have the same pocket origin turn,
  (90, 180, 0) in the rail frame, as the laser's, so no model is mirrored. The pocket fits a picture by the cardinal
  turn that fits best and, among equal ones, the one closest to how the item came in (`IStorage.FitIntoBox`), and each
  light came in lying as it had fallen. The belt check now stores each light turned as the laser was stored, and also
  compares the direction its beam points in the pocket's frame with the laser beam's (within 5 degrees).

Third run (stalled after the laser controls until the runner's limit). The new sequence check read the gun's
Rigidbody while the gun was loose, mounted the light (the gun then becomes a compound body and its own Rigidbody is
destroyed, to be made again after a detach), and read `.position` from the destroyed one: a NullReferenceException in
the stage's coroutine. A Unity coroutine that throws ends, and the run's coroutine waiting on it
(`yield return StartCoroutine`) waits forever. The second run never reached that line, because there the gun's body was
read while the light was still mounted, so it was null and the sequence check skipped itself. Now the gun is moved by
its transform and its body as it is at that moment (`MoveGun`), and the stage, each of its parts, and each light's checks
run through `Safe`, which turns an error into one failed check and goes on. Every wait in the stage ends by itself within
30 s of real time, and `WaitGame` counts game time, so a pause from a focus loss only lengthens a wait (the self-test
unpauses itself at once). The stage takes about 25 s of game time. Its limit is now 180 s.

### The lights' shown names (same 4.3.0)
The owner wants the names H3VR's own spawner shows: Tactical Flashlight, Klashlight, SureGlow Light, Compact Flashlight 1,
Compact Flashlight 2, Scout Flashlight. The cache holds each prefab's `FVRObject.DisplayName` (the table under "What H3VR
has"), never the fallback to the object's name (that would read `KleshFlashLight`, `SureGlowFlashLight`, and so on). For
four lights that DisplayName reads like an internal name. H3VR's spawner pages show the `ItemSpawnerID` assets' own
names instead, which the extractor does not read. `F45Lights.ShownNames` maps H3VR's ItemID to the shown name, and
`F45Lights.LoadDoc` applies it to the loaded document. Everything a player reads comes from that name: the Vendo's list
and item page, the description ("H3VR's <name>. Added by F45-Redux."), the light's object name, and the log lines. The
ItemID stays the identity: content ids, icon files, pose file names, and the self-test's pose expectations. The cache
format is unchanged, so no player converts again. The Vendo's list keeps the order the lights are registered in (the
content system's order, no sorting by name), which is the cache's order and did not change. Self-test: "the six show the
names of H3VR's own spawner, in the list and in their descriptions".

## Revision 4.3: tree wind (tried and taken out)

The trees stand still, as in 4.2. Two ways to give them H3VR's wind were built in 4.3 and removed again before release.
This is the record; the code is gone (it can be rebuilt from here and from the research files).

### What H3VR does (read from the player's install)
- The firs and poplars use NatureManufacture shaders (`Tree Bark Metalic`, `Tree_Leaves_Specular`, `Cross Model
  Shader`; sharedassets11 paths 308, 309, 310). Every pass moves the vertices, the shadow caster too. No WindZone.
- Sideways, with x, z the vertex's world position, t = `_Time.y`, R its vertex color red (the wind mask):
      s1 = sin(0.1 x + 0.7 t), s2 = sin(0.1 z + 0.7 t), k = max(0.1 s1, 0), s1 += k (1 - 2 s1), s2 += k (1 - 2 s2)
      p = sin(0.6 x (1 + 0.0004 t)), q = sin(0.8 z (1 + 0.0004 t))
      A = rotate((p - 1, q - 0.9), by p) + (1, 0.9), B = rotate((p - 0.1, q - 0.3), by sin t) + (0.1, 0.3)
      n = clamp(B + clamp(s1, 0.3, 1) (A - B), 0.3, 0.7)
      offset = R x _WindPower x (n.x + s1 + 0.3 + 0.8 DirX, 0, n.y + s2 + 0.8 DirZ)
- The needles also rise by B x _WindNoisePower x (1 - 0.5 sin(_WindNoiseSpeed t)) x (n.x + 0.0001 y) x (1 - 0.17 D),
  D = (sin(0.5 x + 0.9 t) - 0.5) cos s1 + (sin(0.5 z + 0.9 t) - 0.5) sin s1 + 0.5 (B: vertex color blue; noise power
  0.1, speed 2, dead needles 1; constant buffer offsets 188 to 204 of the needles' caster).
- Sizes over the day level's 652 tree renderers, first 10 minutes: the bend 24 cm RMS, up to 1.06 m (a fir's top leans
  0.1 to 0.6 m, R rising from 0 at the foot to about 0.95 at the top); the crown's parts moving apart (patches of the
  clamped n with fronts 0.3 to 1 m wide); the needles' bob 1.74 cm RMS, up to 13.6 cm, a period of 3.1 s.

### What was tried
1. A rigid tilt of each tree about its foot, moving the top by H3VR's offset. 7.2 cm RMS from H3VR, up to 1.05 m. The
   owner in the headset: "pretty ugly. Not having the curves that H3VR has makes the sway look really weird."
2. GPU skinning, no new shader: every tree renderer a SkinnedMeshRenderer, a fixed root bone and wind bones on a 2 m
   grid (10,404 bones), each vertex weighted by its mask over the three bones of its grid triangle, the bones moved in
   jobs by H3VR's formula at their own x and z; the needles' bob a blend shape per needle mesh (B x noise power, weight
   from the renderer's bones). Against H3VR: the bend 1.4 cm RMS (11.7 cm at most, where a patch front passes between
   bones), the needles' bend and bob together 1.71 cm RMS (10.6 cm). The self-test's baked firs matched within 0.07 cm
   at the top, mid-height, and low vertices. Then sway on Shadow Quality Ultra only, at the owner's wish.

### Why it was taken out
The owner in the headset: "the level is incredibly laggy now, even on turbo potato." The level had been loaded on Ultra,
so its trees were skinned; turning the setting down in the level only stopped the bones. The self-test's frame-time
checks (desktop window, RTX 5090) show the cost was there at rest and at every Shadow Quality: day, frame-time stage,
1.0 ms (4.1, 4.2) against 1.8 to 2.0 ms with skinned trees; per setting Turbo Potato 0.80 against 1.45 ms, Medium 0.95
against 1.89, High 1.05 against 2.03, Ultra 1.25 against 2.41; night 0.7 against 1.1 ms (1.38 per setting). So Unity
processes the 652 skinned renderers every frame whether their bones move or not, and the live wind adds the bone jobs,
10,404 transform writes, about 520 blend weights, and the blend passes. It also took about 325 MB of graphics memory.
Not worth it: removed with every hook (`src\TreeWind.cs`, `src\AutotestWind.cs`, the `Graphics.TreeWind` setting,
which BepInEx's orphan clean-up drops from the config file with its log line, the bench's wind rows).

### What remains
- The cache keeps every tree mesh's four color channels and each tree material's `_Wind*` values (format 8). Harmless:
  the plugin never puts the colors on a mesh (`Assets.Mesh` skips them for meshes marked `wind`).
- The self-test checks (lights run) that the level's own meshes have no color channel off the ground, and that no tree
  renderer is a SkinnedMeshRenderer.

### The cache's mask (extractor 2.11.1)
Extractor 2.11.0 stored every nonzero tree color as 255. UnityPy gives an uncompressed mesh's 8-bit colors as 0 to 255,
and the packer multiplied by 255 again and clamped. The checks passed because they looked only at the lowest and the
top 5 % of the vertices. 2.11.1 divides
by 255 when a mesh's colors are above 1. The plugin's `MinExtractor` is 2.11.1, so a 2.11.0 cache (made only by
unreleased builds) is converted again once. The cache format stays 8. The cache test and the lights self-test now also
check the middle fifth (0.15 to 0.85; 0.49 measured) and the number of distinct red values (at least 16; 251 measured, 2
before). `test_convert.py` checks that a 2.11.0 cache is made again. A full conversion with 2.11.1 took 102 s.

### Default Shadow Quality: Medium
`F45Graphics.DefaultShadow` is Medium, at the owner's wish (H3VR's default was High, and the config description still
says so). Only the default changes: BepInEx keeps a value saved in the config file, and the orphan clean-up only drops
entries no setting binds (`ShadowQuality` is bound before it runs). A config that BepInEx already wrote with High keeps
High, whether or not the player chose it. The settings check expects the default Medium. The self-test runs on the
player's own levels, as before; the checks that need a level set it.

## Revision 4.3.1: the Hub tile says what is going on (plugin 4.3.1, extractor 2.11.2, cache unchanged)

### The fault
A player copied only `F45Redux.dll` into `plugins`, without the zip's `tools` folder. The log said, correctly, that the
converter is missing and the mod is off, and then "the Hub's sandbox panel shows a placeholder tile until the levels are
converted". The tile said "building, please wait" for good. Cause: `FirstRun.Start` started the conversion coroutine
before `BuildingTile.Begin`. A coroutine runs at once up to its first wait, so the checks at its start (the converter,
Python, the cache folder) failed and called `BuildingTile.End` before the tile had begun. `Begin` came after and kept a
tile that nothing would remove. Now `Begin` comes first.

### What the tile shows (`src\TileText.cs`, `src\BuildingTile.cs`)
The tile writes into the grid item's own title and description, where a level shows its name and grid text, on the black
picture. The title shrinks to fit one line (the game's titles fill the tile with about 16 bold letters at full size).
The description wraps and shrinks (the game's longest grid text is two lines of about 35 letters). `TileText` keeps
titles to 26 letters and texts to 72, and `tools\tests\SetupTest.cs` checks that and the wording rules.

- Converting: "Building F45-Redux" and "Looking for H3VR", then "Step n of 10, <step>" from the extractor's new
  `@@F45 step <n> <of> <name>` line (sent with each `stage` line), and for the textures "Step 9 of 10, textures 42%"
  from `@@F45 count <done> <total>` (from its own "textures i/n" log line, every 20 textures). No percent is shown
  that was not counted: the log's progress lines still estimate one from each stage's usual length, the tile does not.
  A thin bar along the picture's bottom edge shows the steps done (and the textures' share of their step), capped
  below full. The poll draws the tile four times a second, and only when the text changed. While another game converts:
  "Waiting for another copy of the game".
- The levels are off: a `Problem` with its own title and fix. `FirstRun.Fail` takes one for each failure, the exit code
  gives one (`Converter.ProblemFor`: 2 H3VR not found, 8 disk space, anything else a failed conversion), and
  `Plugin` (an old copy installed, an exception in `Awake`, patching failed) and `Registration` (the levels could not be
  registered) call `BuildingTile.Fail` themselves. A converting tile turns into the error tile in place. The error tile
  stays until the game ends, or until a registration succeeds after one failed.
- Not a "no levels" case: a damaged or older cache is converted again (the converting tile), and a missing shader
  bundle leaves the levels on with H3VR's look degraded.

The log line on the first tile is the old one while converting, and "the Hub's sandbox panel shows a tile that says why
the levels are off: <title>" for a problem. All other log lines are as they were.

The tile and late levels go only into a panel whose `_sandboxGameMode` is the Sandbox mode, as the panel's own `Awake`
lists levels. 4.3 put the tile, and after a first start the levels, into every `SandboxPanel` with grid items, the
Challenges Range's too.

### Missing files: RETUBED's Mods page replaces a hand-made folder
`modman._replaced` matches installed units by plugin GUID as well as by package key, and a folder put into `plugins` by
hand is a unit of its own. Installing the zip removes `plugins\F45Redux` (or a loose `F45Redux.dll`) whole before the
zip's folder goes in. So the fix is the zip on the Mods page, with no folder to delete first. The game must be closed,
since it holds the DLL open.

### Self-test (`src\AutotestTile.cs`)
`-f45-stage tiles | missing-files | no-h3vr | convert`, in place of `-f45-autotest`. The staged first starts use
`BepInEx\cache\F45Redux-stage`. Each picture frames the tile alone on a blue background. The checks: the texts as
expected; the title one line, not overflowing, at least half the size of a level's title beside it; the text at most
two lines, not overflowing, at least 55% of its full size; in the picture, light pixels in the title's and the text's
boxes and none in a band along the tile's left, right, and top edges; the tile only in the Sandbox panel; nothing in it
selectable. `convert` also checks that the steps never go back, the bar only grows and stays below full, a counted
percent was shown, and the two levels took the tile's place in the Sandbox panel and in no other.

### The pots' side grips back to the computed fit (owner's decision)
In the headset the owner found the hands floating off the pots on the side grips since 4.3.0, and liked them better as
they were. `PotBodyGrip.Fit` poses the glove with `Result.Computed` again, as up to 4.2, so the grips sit where that
fit puts them and the owner's built-in poses are drawn on them as posed. The fit's log line is again the 4.2 one.
4.3.0's other work stays (the level's teardown, the grip stage's hands placed by measurement). The drawn hand's little
finger is then 4 to 6 mm in the clay on a side grip, the owner's chosen look: the grip-choice check of the pots' side
grips reports that depth and fails only when a hand is not held or its glove cannot be read.

### Minimum RETUBED
4.3.1 asks for RETUBED 0.2.15. The plugin still detects only a missing Python (RETUBED before 0.2.12); its line and the
"RETUBED needs an update" tile now name 0.2.15.

### What the first game runs of the tile showed
Once the test stood the player at the panel (the Hub's panels sit under a `UIVolume`, which switches the canvas off
while the head is outside it), the pictures showed two faults the checks reported. The title ran past both edges ("3VR
was not four"): the prefab's title autosizes from 72, the tile's height holds a level's name near 27, and the floor of
40% of 72 (28.8) was above that, so a long title stopped shrinking. The floor is now 20% of the maximum (14.4), half a
level's title, and a title that fits is drawn the size of a level's. The tile also showed a light gray gradient behind
white letters: the grid item draws more than its `Background`. Every other picture in the tile is now switched off
(not a `Mask`'s own graphic) and a dark backing (0.11 gray, the panel is about 0.24) fills the picture under the texts
and the bar. The picture checks now take the backing as the tile's median shade, count letters as pixels 90 above it,
and add a contrast check (backing at most 60 of 255, the title's letters at least 200, the text's at least 110 above the
backing); the title check also asks for the letters inside the title's box and no larger than a level's title.

### The bar, the hyphen, and the levels' names on the tile
The third game run passed every check, but its pictures showed no progress bar: it hung from the picture's bottom edge,
and the picture is larger than the tile and clipped by a mask above it (it zooms on hover), so the bar was outside what
the tile shows. It now hangs from that mask's object (else the tile's root), drawn last in it, 4% of the tile's height.
A picture check now finds it inside the tile, sees its track, measures its light part against the value (within 5%),
and the convert case checks that the light part grew from picture to picture. The description wrapped "F45-" /
"Redux": every "F45-Redux" in the tile's text is now wrapped in TextMeshPro's `<nobr>` tag (the font may have no
non-breaking hyphen), and the text check says on which lines the text broke. At the owner's wish the tile names the two
levels: "Step 3 of 10, Friendly 45" and "Step 4 of 10, Spooky 45" (`TileText.StepName`). The extractor's stage names,
and so the log's "Converting the levels: the day level, 34%" lines, are unchanged.

### Showcase stills and reel (developer build only)
`-f45-stage shot` and `-f45-stage reel` (with `-f45-autotest day`) render showcase pictures of Friendly 45 instead of
testing it (`src\AutotestShot.cs`, `src\AutotestReel.cs`; the release build leaves them out, and the two hooks they need
in `src\Shading.cs` are compiled only without RELEASE).

- The objects: the Vendo is `LevelBuilder.Vendo`. The red target is the level's red steel square,
  `WoodTargetSupportAssemblage1/HangingLargeSquare/SteelPlate_LargeSquare (1)` (material `mtl_TargetMetalRed`, H3VR
  (-3.61, 0.11, 8.7)), the red square on the wooden stand in front of the round plates in the self-test's
  `firing_line` picture. The level's only other red renderer is the Vault's gong (`VaultDay/28 SteelPlateGong`), 166 m
  up the hill.
- The still: six framings behind and beside the Vendo, at 1.6, 2.4, and 3.2 m back along the line from the Vendo to the
  target and 1.65 or 1.85 m above the ground. For each, the side offset (0.3 to 3 m) is searched so that the Vendo's
  right edge lands near 36% of the width, whole in the frame, the camera clear of colliders, and the target in sight.
  The yaw and pitch are then solved so that the target lands at 2/3 of the width and 42% of the height. The field of
  view is 38 degrees vertical, about a 35 mm lens.
- The quality during the render, put back after:
  - shadow map at the largest power of two up to 16384 that the GPU takes (four 8192 cascades; Ultra has 2048, four
    1024 cascades);
  - 600 m of shadow distance (Ultra 320 m), splits at 12, 45, and 160 m (Ultra 5.1, 55.4, and 134.4 m);
  - the bias in texels as the level sets it, so it scales with the finer texels;
  - LOD bias 1000 and maximum LOD level 0, no texture mip limit and no mip streaming, anisotropic filtering forced
    at 16x;
  - the still rendered at 7680x4320 with MSAA 2x, then reduced in linear light to 3840x2160 and to 1920x1080.
  - What these renders cannot raise: the shadow edge filter, which is the resolve shader's fixed filter in the bundle,
    and URP's additional-light shadows, which the game's shaders do not receive.
- The reel: up to seven shots with a hard cut between them, each one steady move of 2.5 to 3 s, the first easing in
  and the last easing out. The game's clock advances 1/24 s per frame (`Time.captureDeltaTime`). Depth of field is
  URP's Bokeh on a global volume above the level's own, from each shot's lens: focal length on URP's 24 mm frame
  height, which also sets the field of view, an f-number, and the focus on the subject at every frame. The frames are
  1920x1080, rendered at 3840x2160 with MSAA 2x and reduced in linear light. `tools\dev\make_reel.py` makes the GIF
  (one palette, Bayer dithering, gifsicle lossy) and the animated WebP with ffmpeg and gifsicle.
