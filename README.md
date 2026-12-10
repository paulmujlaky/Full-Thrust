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

By default the game starts in an empty scene: the bodies, a free camera and the debug windows, with no pad or craft. Fly with W/A/S/D, Q/E down and up, the right mouse button to look, the wheel to change speed, Shift to go faster and Ctrl to go slower. Speed scales with height above the ground. Tab cycles the camera through the craft (when there is one), the bodies and the free camera.

To bring the launch pad and a rocket back, pass a scenario: `launchpad`, `loworbit`, `lunartransfer` or `reentry`. The launch site is graded for the pad only when a scenario other than the empty one is chosen at startup.

The game can be run with various command line arguments to specify the rocket, scenario, and other parameters. For example:

```sh
sh run.sh --rocket harrier --scenario launchpad --throttle 1 --stage 1 --sas --auto-stage --time-scale 8 --frames 3600 --capture-every 450 --camera-distance 140
```

`--camera-site <lat>,<lon>,<height>` pins the camera above a place, and `--camera-speed <m/s>` flies it along `--camera-yaw` at that height above the ground, which streams terrain hard. `--affinity <hex mask>` pins the game to chosen logical processors. On the dev machine's i9-13900K (old microcode), the P-cores corrupt memory under boost, and P-core 0 does it most often. Until the BIOS is updated, use `--affinity FFFF0000` (E-cores only). At 1440p it costs about 0.3 ms a frame.

## Terrain data

Earth and the Moon use real elevation, imagery and land cover baked into tile packs under `data/terrain` (about 2.5 GB, not in the repository). The game will not start without them. Bake them once. Downloads and prepared rasters take about 31 GB in `%LOCALAPPDATA%\FullThrust\terrain-sources` and can be deleted afterwards. Finished faces are kept if a bake is interrupted.

```sh
dotnet run -c Release --project tools/FullThrust.TerrainBake -- all
```

`fetch`, `prepare`, `earth` and `moon` run the steps one at a time. `stats <pack>` summarises a pack, and `map <pack> relief|cover|albedo <prefix> [lat lon span]` renders previews. `--sources` and `--output` move the cache and the packs, `--threads` limits the workers, and `--affinity <hex mask>` pins the bake to chosen cores. Set `FULLTHRUST_TERRAIN` to load packs from another folder. Tests bake small stand-in packs of their own. Data sources and licences are listed in `tools/FullThrust.TerrainBake/NOTICE.md`.

## Tools

On Windows, `./tools/Capture-Visuals.ps1` builds Release once and captures the empty-scene views: `lake`, `coast`, `shore`, `open-water`, `florida` (from orbit) and `haze`. The craft views `pad`, `liftoff`, `capsule`, `engines`, `night-pad`, `staging`, `earth`, `moon` and `reentry` start their own scenarios. Select views and resolution with `./tools/Capture-Visuals.ps1 -View staging,earth,moon,reentry -Window 2560x1440`, and pin cores with `-Affinity FFFF0000`. Each view writes one PNG under `captures/visual-review`. Use `-Output` to keep a separate comparison run.

To hunt flicker, `--capture-tail N` writes the last N consecutive frames, and `--disable-pass CloudShadows,ShadowMaps` switches render passes off by name (spaces optional).

Use the `engines` and `night-pad` views to inspect nozzle alignment and pad lighting. In the game command line, `--camera-part engine-harrier-9` places the camera pivot on that part of the selected rocket.

For a repeatable liftoff view, run the following command. After warmup each rendered frame advances the simulation by 1/60 of a second. The game writes the final frame and reports measured GPU time.

```sh
dotnet run -c Release --project src/FullThrust.Game -- --rocket harrier --scenario launchpad --stage 1 --throttle 1 --sas --camera-distance 110 --camera-yaw 65 --camera-pitch -8 --frames 300 --capture-fps 60 --capture-last --capture-dir captures/liftoff --window 1280x720 --no-overlay --no-vsync
```

To stress test the garbage collector, run the following command:

```sh
dotnet run tools/GcStress/GcStress.cs -- 15
```

To generate models from GLB files, run the following command:

```sh
dotnet run --project tools/FullThrust.ModelGen
```
