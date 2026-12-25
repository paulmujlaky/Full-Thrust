using Brutal.Numerics;
using FullThrust.Core.Flight;
using FullThrust.Core.Space;
using FullThrust.Core.Vehicles;

namespace FullThrust.Game.Flight.Exhaust;

// Turns what the valves in the hull are doing into jets.
public sealed partial class ExhaustSystem {

    // Tells the gas about a hull from its exhaust in the motion table.
    private const int GasSource = 400;

    // Metres a second at which the front and the end of a spurt are seen to run out, how far that is in all, and how thick it is at the port.
    private const float SpurtSpeed = 210;
    private const float SpurtReach = 46;
    private const float SpurtDepth = 3;

    private const float LeakSpeed = 90;
    private const float LeakReach = 24;
    private const float LeakDepth = 1.4f;

    // A dump is mostly liquid that freezes on the way out: tonnes of it a second, where a thruster spends kilograms.
    private const float DumpSpeed = 70;
    private const float DumpReach = 120;
    private const float DumpDepth = 34;

    // The jet is taken up where it has already spread to this many throats across.
    private const float Mouth = 2.2f;

    // Ambient pressure at which the jets give way to puffs, in pascals.
    private const double ThickAir = 6_000;

    private static readonly float3 OxygenIce = new(0.80f, 0.90f, 1.0f);
    private static readonly float3 MethaneIce = new(0.97f, 0.97f, 0.95f);

    private void CollectPorts() {

        foreach (var vessel in _simulation.Vessels) {

            var thin = (float)Math.Clamp(1 - vessel.Environment.Air.Pressure / ThickAir, 0, 1);
            var live = false;

            if (thin <= 0) {

                continue;

            }

            for (var p = 0; p < vessel.Valves.Length; p++) {

                ref readonly var valve = ref vessel.Valves[p];
                var port = vessel.Vehicle.Ports[p];
                var (speed, reach) = port.Kind switch {

                    PortKind.Steer => (SpurtSpeed, SpurtReach),
                    PortKind.Dump => (DumpSpeed, DumpReach),
                    _ => (LeakSpeed, LeakReach),

                };

                if (!vessel.Stages[port.Stage] || valve.Length <= 0) {

                    continue;

                }

                live |= Spurt(vessel, p, port, valve.Age, valve.Length, speed, reach, thin);
                live |= valve.LastLength > 0 && Spurt(vessel, p, port, valve.LastAge, valve.LastLength, speed, reach, thin);

            }

            if (live) {

                var stage = vessel.Vehicle.Stages[vessel.LowestStage];
                var foot = vessel.Position + vessel.Rotation * new double3(0, stage.Base, 0);

                Motions.Track(vessel.Id, GasSource, _origin.ToLocal(foot), SpaceMath.ToFloat(vessel.Rotation * double3.UnitY), (float)stage.Radius + SpurtReach * 0.5f, 0, (float)stage.Data.Length);

            }

        }

    }

    // One opening of a valve: what left first is furthest out, and what left last follows it once the valve has shut.
    private bool Spurt(Vessel vessel, int index, PortSlot port, double age, double length, float speed, float reach, float thin) {

        var tail = (float)(Math.Max(age - length, 0) * speed);

        if (tail >= reach) {

            return false;

        }

        var set = Math.Max(GasSystem.SetPressure(vessel, port.Stage), 1);
        var strength = port.Kind == PortKind.Dump ? 1 : (float)Math.Clamp(vessel.Gas[port.Tank].Pressure / set, 0, 1);

        AddJet(new GasJet(vessel.Position + vessel.Rotation * port.Position, vessel.Rotation * port.Direction, (float)port.Radius * Mouth) {

            Length = reach,
            Spread = port.Kind == PortKind.Steer ? 0.5f : port.Kind == PortKind.Dump ? 0.34f : 0.3f,
            Strength = strength * thin,
            Depth = port.Kind == PortKind.Steer ? SpurtDepth : port.Kind == PortKind.Dump ? DumpDepth : LeakDepth,
            Albedo = vessel.Vehicle.Tanks[port.Tank].Propellant == "CH4" ? MethaneIce : OxygenIce,
            Tail = tail,
            Head = (float)(age * speed) + (float)port.Radius,
            Seed = index * 0.37f,

        });

        return true;

    }

}
