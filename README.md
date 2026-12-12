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

`--focus <n>` starts orbiting a body (system order) with `--camera-distance`, `--camera-yaw` and `--camera-pitch`. `--weather clear|fair|overcast|storm|fog` with `--weather-seed` and `--weather-hours` fixes the weather, `--lighting-quality low|medium|high` sets the cost of reflections and soft shadows, `--water-quality low|medium|high` the fineness of the sea's mesh and whether it refracts the sea floor, and `--cloud-quality low|medium|high` the steps through the cloud layer and the resolution of its shadows. Each defaults to high.

`--camera-site <lat>,<lon>,<height>` pins the camera above a place, and `--camera-speed <m/s>` flies it along `--camera-yaw` at that height above the ground, which streams terrain hard. `--affinity <hex mask>` pins the game to chosen logical processors. On the dev machine's i9-13900K (old microcode), the P-cores corrupt memory under boost, and P-core 0 does it most often. Until the BIOS is updated, use `--affinity FFFF0000` (E-cores only). At 1440p it costs about 0.3 ms a frame.

## Terrain data

Earth and the Moon use real elevation, imagery and land cover baked into tile packs under `data/terrain` (about 2.5 GB, not in the repository). The game will not start without them. Bake them once. Downloads and prepared rasters take about 31 GB in `%LOCALAPPDATA%\FullThrust\terrain-sources` and can be deleted afterwards. Finished faces are kept if a bake is interrupted.

```sh
dotnet run -c Release --project tools/FullThrust.TerrainBake -- all
```

`fetch`, `prepare`, `earth` and `moon` run the steps one at a time. `stats <pack>` summarises a pack, and `map <pack> relief|cover|albedo <prefix> [lat lon span]` renders previews. `terraces source|<pack> [<prefix>]` measures how far height rounding flattens and creases the ground. `--sources` and `--output` move the cache and the packs, `--threads` limits the workers, and `--affinity <hex mask>` pins the bake to chosen cores. Set `FULLTHRUST_TERRAIN` to load packs from another folder. Tests bake small stand-in packs of their own. Data sources and licences are listed in `tools/FullThrust.TerrainBake/NOTICE.md`.

## Captures

`tools/Capture.ps1` is the one capture tool. It builds Release, runs the game headless (any run with `--frames` renders to a hidden window and exits), and writes `<name>.png` plus `<name>.log` (frame and per-pass GPU timings) to `captures/latest`.

```powershell
./tools/Capture.ps1 -View coast,pad              # named views from tools/capture-views.json, or -View all
./tools/Capture.ps1 -Shot '--camera-site 28.5,-80.6,300 --debug-view levels' -Name lod
```

`-Window 2560x1440`, `-Output captures/before`, `-Tail 8` (last 8 frames, for flicker), `-Overlay` (include the debug UI), `-NoBuild`. Set `FULLTHRUST_AFFINITY=FFFF0000` to pin every capture to the E-cores. Add a view by adding a line to `tools/capture-views.json`.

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
