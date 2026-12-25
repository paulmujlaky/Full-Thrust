using Brutal.Numerics;
using FullThrust.Core.Vehicles;

namespace FullThrust.Core.Flight;

// Kelvins over a stage's skin and what they have done to it.
public struct StageHeat {

    // The shield where it is hottest, bare skin where it is hottest, and the side away from the flow.
    public double Tiles;
    public double Skin;
    public double Lee;

    public double Nose;
    public double Engines;

    // Share of the full heat that reaches the most exposed bare skin.
    public double Exposure;

    // The hottest the bare skin has been, and its exposure then.
    public double SkinPeak;
    public double LeePeak;
    public double EnginesPeak;
    public double PeakExposure;

    // Joules per square metre that full exposure would have taken in, and where they came from on average, in the vehicle frame.
    public double Load;
    public double3 Scar;

    // 0 sound to 1 broken.
    public double Damage;

}

public struct PartHeat {

    public double Edge;
    public double Hinge;

    public double Peak;

    // 0 sound to 1 burned through; its surface loses its hold on the air with it.
    public double Burn;

}

// Heat between the air and a vessel's skin. Stagnation flux after Sutton and Graves, written as a film between the wall and the air
// brought to rest, so that the same few lines heat it in an entry and cool it in a breeze.
public static class Heating {

    public const double Ambient = 290;

    public static readonly StageHeat Cold = new() { Tiles = Ambient, Skin = Ambient, Lee = Ambient, Nose = Ambient, Engines = Ambient, Exposure = 1, PeakExposure = 1 };

    private const double FluxConstant = 1.7415e-4;
    private const double Radiation = 5.670374e-8;
    private const double AirHeat = 1005;

    // What the skin radiates to and is warmed by: half the planet, half the sky.
    private const double Surroundings = 250;

    // W/m^2/K that still air at sea level carries off.
    private const double StillAir = 9;
    private const double SeaLevelDensity = 1.225;

    // Share of the full heat that finds its way behind the body, how much more there is where the flow tears off its shoulders,
    // and how the rest falls off round the side that faces it.
    public const double Sheltered = 0.035;
    private const double Shoulder = 0.065;
    private const double Falloff = 1.5;

    // An engine's own exhaust holds the airstream off the stage's end.
    private const double Veiled = 0.15;

    // Leftover propellant burns between these speeds in m/s.
    private const double BurnsFrom = 500;
    private const double BurnsFull = 1000;

    // A hinge is open to air from outboard, more so from the unshielded side and from the nose.
    private const double HingeLee = 0.5;
    private const double HingeFore = 0.35;

    // Extra share of the heat a hinge takes once it is a hole.
    private const double HingeHole = 0.2;

    // Flux through a burned out hinge that breaks the ship up in this many seconds.
    private const double BreachFlux = 100_000;
    private const double BreachSeconds = 25;

    private readonly record struct Stream(double Density, double Speed, double Stagnation, bool Burning, double3 Direction);

    // Works for any length of step, as warp takes long ones.
    public static void Update(Vessel vessel, double deltaTime) {

        var environment = vessel.Environment;
        var speed = environment.AirSpeed;
        var toLocal = doubleQuat.Conjugate(vessel.Rotation);
        var direction = speed > 1 ? toLocal * environment.AirVelocity / speed : double3.Zero;
        var air = environment.Air;
        var still = air.Density > 0 ? air.Temperature : Surroundings;
        var stream = new Stream(air.Density, speed, still + speed * speed / (2 * AirHeat), vessel.Thrust <= 0, direction);
        var lowest = vessel.LowestStage;
        var highest = vessel.HighestStage;
        var hull = lowest >= 0 ? vessel.Vehicle.Stages[lowest].Radius : 1;

        vessel.HeatFlux = Flux(air.Density, speed, hull);

        for (var s = 0; s < vessel.Stages.Length; s++) {

            if (vessel.Stages[s]) {

                WarmStage(vessel, s, stream, s == highest, s == lowest, deltaTime);

            }

        }

        for (var p = 0; p < vessel.Parts.Length; p++) {

            if (vessel.Parts[p]) {

                WarmPart(vessel, p, stream, deltaTime);

            }

        }

    }

    // W/m^2 on a cold edge of this radius square on to the flow.
    public static double Flux(double density, double speed, double radius) => FluxConstant * Math.Sqrt(density / radius) * speed * speed * speed;

    // Share of the full heat on skin whose normal makes this cosine with the oncoming air. Mirrored in Shaders/heat.glsl.
    public static double Share(double cosine) {

        var near = Math.Clamp(cosine / 0.6 + 1, 0, 1);

        return Sheltered + Shoulder * near * near * (3 - 2 * near) + (1 - Sheltered - Shoulder) * Math.Pow(Math.Clamp(cosine, 0, 1), Falloff);

    }

    // Why the heat broke the vessel, or null while it holds.
    public static string? Failure(Vessel vessel) {

        var through = false;
        var broken = false;

        for (var p = 0; p < vessel.Parts.Length; p++) {

            through |= vessel.Parts[p] && vessel.PartHeat[p].Burn >= 1;

        }

        for (var s = 0; s < vessel.Stages.Length; s++) {

            broken |= vessel.Stages[s] && vessel.StageHeat[s].Damage >= 1;

        }

        return broken ? through ? "burned through at a flap and broke up" : "burned up" : vessel.IsDebris && through ? "burned up" : null;

    }

    private static void WarmStage(Vessel vessel, int index, in Stream stream, bool leads, bool trails, double deltaTime) {

        var stage = vessel.Vehicle.Stages[index];
        var data = stage.Data.Thermal;
        var direction = stream.Direction;
        var side = Math.Sqrt(direction.X * direction.X + direction.Z * direction.Z);
        var flux = Flux(stream.Density, stream.Speed, stage.Radius);

        ref var heat = ref vessel.StageHeat[index];

        var tiles = 0.0;
        var bare = side;

        if (data.ShieldAzimuthDeg is { } azimuth && side > 1e-6) {

            var facing = double3.Dot(direction, VehicleDefinition.OnRing(1, azimuth * Math.PI / 180, 0)) / side;
            var past = Math.Acos(Math.Clamp(facing, -1, 1)) - data.ShieldSpanDeg * Math.PI / 180;

            tiles = side * Math.Cos(Math.Clamp(past, 0, Math.PI / 2));
            bare = side * Math.Cos(Math.Max(-past, 0));

        }

        heat.Exposure = Share(bare);

        // Whatever end is joined to another stage is out of the air.
        var nose = leads ? Share(direction.Y >= 0 ? 1 : side) : Sheltered;
        var engines = trails ? Share(-direction.Y) * (stream.Burning ? 1 : Veiled) : Sheltered;

        Warm(ref heat.Tiles, data.Tiles, Share(tiles), stream, deltaTime);
        Warm(ref heat.Skin, data.Skin, heat.Exposure, stream, deltaTime);
        Warm(ref heat.Lee, data.Skin, Sheltered, stream, deltaTime);
        Warm(ref heat.Nose, data.Nose, nose, stream, deltaTime);
        Warm(ref heat.Engines, data.Engines, engines, stream, deltaTime);

        if (heat.Skin >= heat.SkinPeak) {

            heat.SkinPeak = heat.Skin;
            heat.PeakExposure = heat.Exposure;

        }

        heat.LeePeak = Math.Max(heat.LeePeak, heat.Lee);
        heat.EnginesPeak = Math.Max(heat.EnginesPeak, heat.Engines);

        var taken = flux * deltaTime;

        if (taken > 0) {

            heat.Load += taken;
            heat.Scar += (direction - heat.Scar) * (taken / heat.Load);

        }

        heat.Damage += Wear(heat.Skin, data.Skin, deltaTime) + (data.ShieldAzimuthDeg is null ? 0 : Wear(heat.Tiles, data.Tiles, deltaTime)) + Wear(heat.Nose, data.Nose, deltaTime) + Wear(heat.Engines, data.Engines, deltaTime);

        foreach (var p in stage.Parts) {

            if (vessel.Parts[p] && vessel.PartHeat[p].Burn >= 1) {

                heat.Damage += Math.Min(flux / BreachFlux, 1) * deltaTime / BreachSeconds;

            }

        }

    }

    private static void WarmPart(Vessel vessel, int index, in Stream stream, double deltaTime) {

        var slot = vessel.Vehicle.Parts[index];

        if (vessel.Vehicle.Stages[slot.Stage].Data.Thermal.For(slot.Data.Id) is not { } data) {

            return;

        }

        ref var heat = ref vessel.PartHeat[index];

        var outward = VehicleDefinition.OnRing(1, slot.Azimuth, 0);
        var across = double3.Dot(stream.Direction, outward);

        // Some edge always faces the flow, unless the body stands in the way.
        var edge = vessel.IsDebris ? 1 : Share(Math.Clamp((across + 1) / 0.5, 0, 1));

        Warm(ref heat.Edge, data.Edge, edge, stream, deltaTime);
        heat.Peak = Math.Max(heat.Peak, heat.Edge);
        heat.Burn += Wear(heat.Edge, data.Edge, deltaTime);

        if (data.Hinge is { } hinge && !vessel.IsDebris) {

            var open = double3.Normalize(outward + Leeward(vessel, slot.Stage) * HingeLee + double3.UnitY * HingeFore);

            Warm(ref heat.Hinge, hinge, Math.Min(Share(double3.Dot(stream.Direction, open)) + HingeHole * heat.Burn, 1), stream, deltaTime);
            heat.Burn += Wear(heat.Hinge, hinge, deltaTime);

        }

        heat.Burn = Math.Min(heat.Burn, 1);

    }

    private static double3 Leeward(Vessel vessel, int stage) {

        return vessel.Vehicle.Stages[stage].Data.Thermal.ShieldAzimuthDeg is { } azimuth ? -VehicleDefinition.OnRing(1, azimuth * Math.PI / 180, 0) : double3.Zero;

    }

    // Share of what a wall withstands that this step used up.
    private static double Wear(double temperature, WallData wall, double deltaTime) => Math.Max(temperature / wall.Limit - 1, 0) * 10 * deltaTime / wall.Endurance;

    private static void Warm(ref double temperature, WallData wall, double share, in Stream stream, double deltaTime) {

        var burning = stream.Burning ? wall.Burning * Math.Clamp((stream.Speed - BurnsFrom) / (BurnsFull - BurnsFrom), 0, 1) * Math.Min(stream.Density * 100, 1) : 0;
        var source = stream.Stagnation + burning;
        var film = share * 2 * AirHeat * FluxConstant * Math.Sqrt(stream.Density / wall.Radius) * stream.Speed + StillAir * Math.Sqrt(stream.Density / SeaLevelDensity);
        var glow = wall.Emissivity * Radiation;
        var given = film * source + glow * Math.Pow(Surroundings, 4);

        // Where it would settle: Newton's steps close in on it from above.
        var settled = Math.Min(Math.Pow(given / glow, 0.25), Math.Max(source, Surroundings));

        for (var i = 0; i < 4; i++) {

            var cubed = settled * settled * settled;

            settled -= (film * settled + glow * cubed * settled - given) / (film + 4 * glow * cubed);

        }

        var rate = (film + glow * (temperature * temperature + settled * settled) * (temperature + settled)) / wall.Capacity;

        temperature = settled + (temperature - settled) * Math.Exp(-rate * deltaTime);

    }

}
