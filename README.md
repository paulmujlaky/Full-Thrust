# Full-Thrust
A spaceflight simulation game in the spirit of Kerbal Space Program, developed off of the BRUTAL custom-engine framework.

## Planned Features
- Realistic orbital mechanics and physics simulation
- Customizable spacecraft design and construction
- Mission/node planning and execution
- High-fidelity graphics and effects

## Later Features
- Multiplayer support

## Motivation
Many spaceflight simulation games exist, but few are high fidelity and realistic. Full-Thrust aims to be both visually striking as well as physically
accurate, including realistic pneumatics, engine characteristics, and mechanics. The goal is to create a game that is equally fun and educational.

## Development Status
The game is currently in the early stages of development.

## Building
Requires the .NET 10 SDK and a Vulkan 1.3 GPU on Windows. Install the LunarG Vulkan SDK to enable validation layers.

```sh
sh build.sh
dotnet test
sh run.sh
```

## Running

From Git Bash, use `sh build.sh -c Release` for a Release build. The default build and run configuration is Debug. Pass game flags directly to `sh run.sh`.

The game is a free camera over the bodies, with the debug windows. Vessels, parts and the launch pad were removed ahead of an asset overhaul; the orbital mechanics, simulation clock and physics interfaces remain for them. Fly with W/A/S/D, Q/E down and up, the right mouse button to look, the wheel to change speed, Shift to go faster and Ctrl to go slower. Speed scales with height above the ground. Tab cycles the camera through the bodies and the free camera.

For example, a scripted run that captures a frame every 450:

```sh
sh run.sh --camera-site 28.5,-80.6,300 --camera-yaw 60 --weather fair --frames 3600 --capture-every 450
```

`--focus <n>` starts orbiting a body (system order) with `--camera-distance`, `--camera-yaw` and `--camera-pitch`. `--weather clear|fair|overcast|storm|fog` with `--weather-seed` and `--weather-hours` fixes the weather, `--lighting-quality low|medium|high` sets the cost of reflections and soft shadows, `--water-quality low|medium|high` the fineness of the sea's mesh and whether it refracts the sea floor, `--cloud-quality low|medium|high` the steps through the cloud layer, the resolution of its shadows and, at low, a march of a quarter of its pixels a frame, and `--scatter-quality low|medium|high` how far out grass and plants keep full detail and cast shadows. `--render-scale <0.25-1>` renders the scene at a fraction of the window's resolution and lets TAA upscale it. `--quality low|medium|high` sets the default for all of these; it is medium, which renders at 0.67 scale, and `--quality high` gives the full-cost image at native resolution.

`--camera-site <lat>,<lon>,<height>` pins the camera above a place, and `--camera-speed <m/s>` flies it along `--camera-yaw` at that height above the ground, which streams terrain hard. `--affinity <hex mask>` pins the game to chosen logical processors. On the dev machine's i9-13900K (old microcode), the P-cores corrupt memory under boost, and P-core 0 does it most often. Until the BIOS is updated, use `--affinity FFFF0000` (E-cores only). At 1440p it costs about 0.3 ms a frame.

## Terrain

Terrain is generated as it streams in. Only the broad shapes are real: continents, coastlines and the general lie of the land come from smoothed grids in `data/landmass` (about 32 MB, in the repository). Mountains, valleys, lakes, craters, climate and land cover are procedural layers on top. Each body lists its layers and their settings under `terrain.layers` in `data/celestial/earth-moon.json`. Register a new layer type in `TerrainLayers.Factories`.

The grids only need remaking to change their smoothing or resolution. `tools/FullThrust.Landmass` builds them from ETOPO 2022 (15 arc-second tiles, under `etopo15s`) and LOLA `LDEM_128.IMG` (under `lola`). Both are read from `%LOCALAPPDATA%\FullThrust\terrain-sources`, or from the folder given by `--sources`.

```sh
dotnet run -c Release --project tools/FullThrust.Landmass -- earth moon
dotnet run -c Release --project tools/FullThrust.Landmass -- preview earth 46.3 8.5 400 alps
```

`preview <body> <lat> <lon> <span km> [name]` draws the generated terrain and its land cover to `captures/landmass`, and reports what one sample costs. `profile <body> <lat> <lon> <span km> <resolution m>` times each layer, and `scan <body> <south> <north> <west> <east> <rows> <cols>` prints a text map of sea, lakes, beaches and cover, useful for placing capture views. Sources and licences are listed in `data/landmass/NOTICE.md`.

## Clouds

Clouds are procedural. The weather map is a ring of keyframes in a 3D texture, half an hour apart, with the next one built a few frames at a time. Every cloud field is a function of place on the body and of time alone: the layer turns east round the axis with its wind, so no cloud changes shape because the camera moved. The map traces its fields upstream through a curl flow, which winds systems into spirals and filaments, and organises shallow cumulus by climate and regime: none under the highs, clusters and bands over the trades, open cells in the cold air behind fronts. The layer turns that into streets along the wind and rings round clear cells. Close up, the layer is ray-marched at half resolution: strides skip clear air, fine steps take over inside cloud, and the step offset changes every frame so the temporal resolve averages the steps away. Once a pixel spans whole cumulus heaps (about 1 km), the march gives way to a sheet built from the same heap field: each column's share of cloud and height give its transmittance in closed form, so orbit views have no samples to dither. TAA moves cloud pixels with the planet at the distance the march found them, rather than as sky at infinity.

## Captures

`tools/Capture.ps1` is the one capture tool. It builds Release, runs the game headless (any run with `--frames` renders to a hidden window and exits), and writes `<name>.png` plus `<name>.log` (frame and per-pass GPU timings) to `captures/latest`.

```powershell
./tools/Capture.ps1 -View coast,pad              # named views from tools/capture-views.json, or -View all
./tools/Capture.ps1 -Shot '--camera-site 28.5,-80.6,300 --debug-view levels' -Name lod
```

`-Window 2560x1440`, `-Output captures/before`, `-Tail 8` (last 8 frames, for flicker), `-Overlay` (include the debug UI), `-NoBuild`, `-Extra '<flags>'` (added to every shot, e.g. `--quality high`). Set `FULLTHRUST_AFFINITY=FFFF0000` to pin every capture to the E-cores. Add a view by adding a line to `tools/capture-views.json`.

Useful game flags in a shot: `--sun <azimuth>,<elevation>`, `--ev100 <n>`, `--debug-view ao|cascades|levels`, `--disable-pass CloudShadows,ShadowMaps`, `--no-taa`, `--no-scatter`. F12 saves a screenshot in an interactive session.

### Measuring motion

A scripted camera makes a run repeatable frame for frame. `--time-scale 0` freezes the world, `--capture-fps <n>` steps the camera by pose instead of by the clock, `--warmup-frames <n>` settles the histories first, `--camera-climb <factor per second>` and `--camera-turn <deg/s>` add a climb and a turn to `--camera-speed`, and `--camera-hold <n>` renders each captured pose n times, so its capture is the settled image of that pose.

`tools/FullThrust.FrameDiff` turns such captures into numbers, in 8-bit levels of luma:

```
dotnet run -c Release --project tools/FullThrust.FrameDiff -- flicker <dir>           # still camera: what changes without cause
dotnet run -c Release --project tools/FullThrust.FrameDiff -- compare <moving> <held> # motion: each frame against its settled pose
dotnet run -c Release --project tools/FullThrust.FrameDiff -- wobble <dir>            # consecutive poses: crawling and flicker
dotnet run -c Release --project tools/FullThrust.FrameDiff -- steps <dir>             # a sweep: pops
```

`--rect x0,y0,x1,y1` limits a measure to part of the frame, and `--map <png>` writes it per pixel. The game also runs without a GPU under Mesa's lavapipe (`xvfb-run`), slowly but exactly, which is enough for these.

## Models

To regenerate the scatter models (trees, shrubs, grasses, rocks) from `data/models/recipes-scatter.json`, run:

```sh
dotnet run --project tools/FullThrust.ModelGen
```
