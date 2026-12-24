# Full-Thrust
A spaceflight simulation game in the spirit of Kerbal Space Program, developed off of the BRUTAL custom-engine framework.

[![Header](/docs/header.png)](/docs/header.png)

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

## Building and Running
Requires the .NET 10 SDK and a Vulkan 1.3 GPU on Windows. Install the LunarG Vulkan SDK to enable validation layers.

```sh
sh tools/build.sh
dotnet test
sh tools/run.sh --affinity FFFF0000 # for CPUs with degraded P-cores
```

Fly with W/A/S/D, Q/E down and up, the right mouse button to look, the wheel to change speed, Shift to go faster and Ctrl to go slower. Tab cycles the camera through the bodies and the free camera.
