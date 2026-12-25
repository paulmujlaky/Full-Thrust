# Full-Thrust
A spaceflight simulation game in the spirit of Kerbal Space Program, developed off of the BRUTAL custom-engine framework.

[![Header](/docs/header.png)](/docs/header.png)

## Features
- Realistic orbital mechanics, aerodynamics and physics simulation
- Vehicles designed stage by stage, down to an engine's throat, nozzle, mixture and pumps
- Missions put together from plain choices: where to land, which orbit, when to release the payload, and rules for the autopilot
- Starship, Falcon 9 and Falcon Heavy to start from
- High-fidelity graphics and effects

## Planned Features
- Vehicles from more manufacturers
- Missions beyond Earth orbit

## Later Features
- Multiplayer support

## Motivation
Many spaceflight simulation games exist, but few are high fidelity and realistic. Full-Thrust aims to be both visually striking as well as physically
accurate, including realistic pneumatics, engine characteristics, and mechanics. The goal is to create a game that is equally fun and educational.

## Development Status
The game is currently in the early stages of development.

## Building and Running
Requires the .NET 10 SDK and a Vulkan 1.3 GPU on Windows. Install the LunarG Vulkan SDK to enable validation layers.

```sh
sh tools/fetch-mods.sh # once
sh tools/build.sh
dotnet test
sh tools/run.sh
sh tools/run.sh --affinity FFFF0000 # for CPUs with degraded P-cores
```

The vehicles, launch pads and ships come from Kerbal Space Program mods that may not be passed on: `fetch-mods.sh` downloads and converts them, about 1.3 GB.
The game does not start without them.

The game opens on the hangar. Pick a vehicle and a mission with the arrow keys or the mouse and press Enter to launch, or V and M to change them.
Changing one of the game's own designs makes a copy, which is saved as you go. Every mission is simulated in the background first, to find what
it needs and to tell whether it works out.

On the pad, press SPACE to launch. F turns the autopilot on or off, W/A/S/D and Q/E steer, Shift and Ctrl throttle, Tab switches vehicle and C the camera.
The rest of the keys are under Esc, Settings, Keys.
