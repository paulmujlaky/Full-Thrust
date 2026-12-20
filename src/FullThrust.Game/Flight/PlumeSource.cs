using Brutal.Numerics;
using FullThrust.Core.Flight;
using FullThrust.Core.Space;
using FullThrust.Core.Vehicles;
using FullThrust.Game.Rendering;
using FullThrust.Game.Rendering.Volumetrics;

namespace FullThrust.Game.Flight;

// Exhaust of every burning stage as one plume volume per engine cluster, plus a light on what the flame shines on.
// A propellant's exhaust profile gives the flame its colour, soot and brightness; the nozzle's exit pressure against the air's gives it its shape.
public sealed class PlumeSource : IVolumeSource {

    // Radiance of a kerosene flame's core in daylight exposure terms, per metre of depth through a plume one metre in radius.
    private const float Radiance = 6.0e5f;

    private readonly FlightSimulation _simulation;
    private readonly FloatingOrigin _origin;
    private readonly PointLights _lights;
    private readonly Dictionary<EngineData, ExhaustProfile> _profiles = [];

    public PlumeSource(FlightSimulation simulation, FloatingOrigin origin, PointLights lights, VehicleCatalog vehicles, ExhaustCatalog exhausts) {

        _simulation = simulation;
        _origin = origin;
        _lights = lights;

        // Resolved up front so a misspelt profile fails at load, not at ignition.
        foreach (var vehicle in vehicles.Vehicles) {

            foreach (var slot in vehicle.Engines) {

                _profiles[slot.Engine.Data] = exhausts.Find(slot.Engine.Data.Exhaust);

            }

        }

    }

    private readonly VolumeList _plumes = new(16);

    public bool Visible => true;

    public void Collect(VolumeList volumes) {

        foreach (ref readonly var plume in _plumes.Items) {

            volumes.Add(plume);

        }

    }

    // Gathers this frame's plumes and adds their lights; call once the frame's lights have been cleared.
    public void Update() {

        _plumes.Clear();

        // Indexed, as enumerating the read-only list would box its enumerator every frame.
        for (var v = 0; v < _simulation.Vessels.Count; v++) {

            var vessel = _simulation.Vessels[v];

            if (vessel.Thrust <= 0) {

                continue;

            }

            for (var s = 0; s < vessel.Stages.Length; s++) {

                if (vessel.Stages[s]) {

                    AddStage(_plumes, vessel, vessel.Vehicle.Stages[s]);

                }

            }

        }

    }

    // Neighbouring bells merge into one column within a few diameters, so a stage's engines are drawn as one jet; a ring of bells is shown apart near the nozzles.
    private void AddStage(VolumeList volumes, Vessel vessel, StageDefinition stage) {

        var vehicle = vessel.Vehicle;
        var thrust = 0.0;
        var full = 0.0;
        var exit = double3.Zero;
        var push = double3.Zero;
        var area = 0.0;
        var throttle = 0.0;
        var lit = 0;
        EngineDefinition? engine = null;

        foreach (var e in stage.Engines) {

            var state = vessel.Engines[e];

            if (state.Thrust <= 0) {

                continue;

            }

            var definition = vehicle.Engines[e].Engine;
            var pose = vessel.EnginePoses[e];
            var down = double3.Normalize(double3.Cross(state.Gimbal, double3.UnitY) + double3.UnitY) * -1;

            thrust += state.Thrust;
            full += definition.Data.ThrustVacuum;
            exit += (pose.Position + down * definition.Data.Length) * state.Thrust;
            push += down * state.Thrust;
            area += definition.ExitArea;
            throttle += state.Level;
            lit++;

            // The widest bell sets the look where a stage mixes engines.
            if (engine is null || definition.ExitArea > engine.ExitArea) {

                engine = definition;

            }

        }

        if (engine is null || thrust <= 0) {

            return;

        }

        exit /= thrust;
        throttle /= lit;

        var profile = _profiles[engine.Data];
        var level = (float)Math.Clamp(thrust / full, 0, 1);
        var bell = (float)(engine.Data.ExitDiameter * 0.5);
        var radius = (float)Math.Sqrt(area / Math.PI);
        var axis = double3.Normalize(push);

        // A ring of bells around the cluster's centre: how far out it sits, how many are on it, and where one of them is.
        var ringRadius = 0.0;
        var ringCount = 0;
        var ringArm = double3.Zero;
        var inside = 0;

        if (lit >= 3) {

            foreach (var e in stage.Engines) {

                if (vessel.Engines[e].Thrust > 0) {

                    ringRadius = Math.Max(ringRadius, Transverse(vessel.EnginePoses[e].Position - exit, axis).Length());

                }

            }

            foreach (var e in stage.Engines) {

                if (vessel.Engines[e].Thrust <= 0) {

                    continue;

                }

                var arm = Transverse(vessel.EnginePoses[e].Position - exit, axis);

                if (arm.Length() > ringRadius * 0.85) {

                    ringCount++;
                    ringArm = arm;

                } else {

                    inside++;

                }

            }

        }

        var ringed = ringCount >= 3 && ringRadius > bell;
        var mouth = ringed ? (float)ringRadius + bell : radius;

        // Exit pressure over ambient: below 1 the air squeezes the jet (over-expanded), above 1 the jet bursts outwards (under-expanded),
        // and by a ratio in the thousands it is the wide, faint fan of a vacuum burn.
        var ambient = Math.Max(vessel.Environment.Air.Pressure, 1e-3);
        var ratio = engine.ExitPressure * throttle / ambient;
        var thin = (float)Math.Clamp(Math.Log10(Math.Max(ratio, 1)) / 3, 0, 1);
        var spread = ratio < 1 ? float.Lerp(0.02f, 0.05f, (float)ratio) : float.Lerp(0.05f, 0.45f, thin);
        var length = radius * float.Lerp((float)profile.LengthSeaLevel, (float)profile.LengthVacuum, thin) * MathF.Sqrt(level);

        // Shock cells form whenever the nozzle is off its design pressure and wash out as the air thins; each is about 1.3 jet diameters
        // times sqrt(M^2 - 1) long (Prandtl), the jet having swollen or shrunk from the bell to match the air.
        var mismatch = (float)Math.Clamp(Math.Abs(Math.Log(ratio)) / 0.25, 0, 1);
        var jetMach = engine.JetMach(ambient, throttle);
        var jetDiameter = 2 * bell * Math.Sqrt(Math.Clamp(ratio, 0.6, 3));
        var cell = (float)(1.306 * jetDiameter * Math.Sqrt(Math.Max(jetMach * jetMach - 1, 0.05)));

        // The shader measures cells against the whole column and shrinks them to a single bell where bells are drawn apart.
        var spacing = ringed ? cell * mouth / bell : cell * radius / bell;
        var diamonds = (float)profile.Diamonds * mismatch * (1 - thin);

        var start = _origin.ToLocal(vessel.Position + vessel.Rotation * exit);
        var direction = SpaceMath.ToFloat(double3.Normalize(vessel.Rotation * axis));
        var flame = SpaceMath.ToFloat(VehicleDefinition.Vector(profile.Flame, "flame"));
        var sheath = SpaceMath.ToFloat(VehicleDefinition.Vector(profile.Sheath, "sheath"));
        var soot = SpaceMath.ToFloat(VehicleDefinition.Vector(profile.SootColor, "sootColor"));

        // Afterburning with the air carries most of a clean flame's light, so it fades with altitude far more than a sooty one.
        var fade = float.Lerp(1, (float)profile.VacuumBrightness, thin);
        var power = Radiance * level * fade / MathF.Max(radius, 0.2f);
        var glow = flame * (power * (float)profile.Brightness);
        var widest = mouth + length * (spread + 0.02f);
        var center = start + direction * (length * 0.5f);
        var ring = ringed ? SpaceMath.ToFloat(vessel.Rotation * (double3.Normalize(ringArm) * ringRadius)) : center;

        volumes.Add(new VolumePrimitive {

            // A positive bell count also draws the engines inside the ring; a negative one leaves the middle empty.
            Kind = new int4((int)VolumeKind.Plume, 28, 2, ringed ? (inside > 0 ? ringCount : -ringCount) : 0),
            Position = new float4(ring, MathF.Sqrt(length * length * 0.25f + 4 * widest * widest)),
            Axis = new float4(direction, length),
            Medium = new float4(soot, (float)profile.Soot * 0.6f / MathF.Max(radius, 0.2f)),
            Emission = new float4(glow, 0.3f),
            Params0 = new float4(start, mouth),
            Params1 = new float4(spread, spacing, diamonds, thin),
            Params2 = new float4(sheath, (float)profile.Core),

        });

        // What the flame lights around it.
        _lights.Add(start + direction * (length * 0.2f), radius * 3, flame * (power * (float)profile.Light * radius * radius * length * 0.02f));

    }

    private static double3 Transverse(double3 offset, double3 axis) => offset - axis * double3.Dot(offset, axis);

}
