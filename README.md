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
sh tools/run.sh
sh tools/run.sh --affinity FFFF0000 # for CPUs with degraded P-cores
```

To launch, press SPACE. F hands over to the assist, W/A/S/D and Q/E steer, Shift and Ctrl throttle, Tab switches vehicle and C the camera. 
The rest of the keys are under Esc, Settings, Keys.
