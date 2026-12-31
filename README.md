# Full-Thrust
A spaceflight simulation game in the spirit of Kerbal Space Program, developed off of the BRUTAL custom-engine framework.

[![Header](/docs/header.png)](/docs/header.png)

## Features
- Realistic orbital mechanics, aerodynamics and physics simulation
- Vehicles designed stage by stage, down to an engine's throat, nozzle, mixture and pumps
- Missions put together from plain choices: where to land, which orbit, when to release the payload, and rules for the autopilot
- Starship, Falcon 9, Falcon Heavy, New Glenn, New Shepard, Vulcan, Zhuque-3, Soyuz, Saturn V, SLS and the Space Shuttle to start from
- Apollo 11 to the Moon and back, with docking, and Artemis I and II round it
- Four Shuttle missions, from the first flight to the last visit to the ISS, with the robot arm at work and a landing on the runway, by autopilot or by hand
- High-fidelity graphics and effects
- Sound that travels as it should, with delay, Doppler and sonic booms, and a soundtrack that follows the flight

## Planned Features
- Vehicles from more manufacturers
- Missions beyond the Moon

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
sh tools/fetch-terrain.sh # once
sh tools/fetch-audio.sh # once, optional
sh tools/build.sh
dotnet test
sh tools/run.sh
sh tools/run.sh --debug # the debug build, slower
sh tools/run.sh --affinity FFFF0000 # for CPUs with degraded P-cores
```
