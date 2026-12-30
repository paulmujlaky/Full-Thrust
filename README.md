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

The vehicles, launch pads and ships come from Kerbal Space Program mods that may not be passed on: `fetch-mods.sh` downloads and converts them, about 2.5 GB,
along with the maps and textures that the ground and buildings round the launch sites are made from.
The game does not start without them.

The ground of the Earth and the Moon is made from satellite measurements, too large to keep here: `fetch-terrain.sh` downloads and bakes them. The game and its
tests need it; its first lines say how much room it takes, and `data/landmass/NOTICE.md` where the measurements come from.

The sounds and the music may not be passed on either. `fetch-audio.sh` cuts the sounds from recordings and from an installed Kerbal Space Program, and needs
yt-dlp and ffmpeg; its first lines say which mods, and `KSP_DIR` where the game is. The music is converted from `soundtrack_files/`, if that is there. Whatever
is missing stays silent. What plays when, and how loud, is in `data/audio`; the volumes are under Esc, Settings.

The game leads from a rocket to a mission to the launch. A rocket can also be built from parts of the others and tanks of any size: drag parts from the shelf onto it and pull a tank's arrows to size it. There the right mouse button turns the view, the wheel or a drag with the middle button moves it up and down, Shift and the wheel zoom, and Home puts it back; X changes how many boosters, legs, fins or thrusters are in hand. Payload, landings and the flight plan can be changed before launching, all with the mouse.
Every mission is simulated in the background first, to find what
it needs and to tell whether it works out.

On the pad, press SPACE to launch. F turns the autopilot on or off, W/A/S/D and Q/E steer, Shift and Ctrl throttle, Tab switches vehicle and C the camera.
When the Shuttle glides, Shift and Ctrl close and open its speedbrake, and G lowers the wheels and then lets out the chute. Fly towards the small diamond.

On the Shuttle's way up, Backspace offers the ways out that are open, one after the other, and Enter takes the one shown: back to the launch site, across the Atlantic, or into a lower orbit. If a main engine fails, the autopilot picks one itself.
Failures (Esc, Settings) can be off, realistic, as for vehicles long in service, or frequent, as in their early days: a Starship of today, say. Engines burn up or burst, tanks and solid motors give way, pads burn, and
whatever strays is destroyed from the ground. K, pressed twice, does that by hand. F3 has a panel that makes any of it happen, as does `--fail tank@4`: tank, four seconds in; the
others are shutdown, green, engine, fire, pad, joint, case and terminate.
The rest of the keys are under Esc, Settings, Keys.
