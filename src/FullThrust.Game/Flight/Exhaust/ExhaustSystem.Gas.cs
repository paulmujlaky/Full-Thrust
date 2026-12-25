using Brutal.Numerics;
using FullThrust.Core.Flight;
using FullThrust.Core.Space;
using FullThrust.Core.Vehicles;
using FullThrust.Game.Rendering;

namespace FullThrust.Game.Flight.Exhaust;

// Turns what the valves in the hull are doing into jets.
public sealed partial class ExhaustSystem {

    // Pascals of air at which the last of a port's jets is gone, and between which puffs take their place.
    public const double JetLimit = 6_000;
    public const double PuffOnset = 1_500;
    public const double PuffFull = 9_000;

    // The jet is taken up where it has already spread to this many throats across.
    private const float Mouth = 2.2f;

    // Metres a second at which a jet runs out and how far, how much it widens each metre, how thick it is at the port, and metres out to which it all but hides what moves behind it.
    private readonly record struct PortJet(float Speed, float Reach, float Spread, float Depth, float Cover);

    private static readonly PortJet SteerJet = new(210, 46, 0.5f, 3, 23);
    private static readonly PortJet BleedJet = new(90, 24, 0.3f, 1.4f, 12);

    // A dump is mostly liquid that freezes on the way out: tonnes of it a second, where a thruster spends kilograms.
    private static readonly PortJet DumpJet = new(70, 120, 0.34f, 34, 40);

    private static readonly float3 OxygenIce = new(0.80f, 0.90f, 1.0f);
    private static readonly float3 MethaneIce = new(0.97f, 0.97f, 0.95f);

    private void CollectPorts() {

        foreach (var vessel in _simulation.Vessels) {

            var thin = (float)Math.Clamp(1 - vessel.Environment.Air.Pressure / JetLimit, 0, 1);
            var cover = 0f;

            if (thin <= 0) {

                continue;

            }

            for (var p = 0; p < vessel.Valves.Length; p++) {

                ref readonly var valve = ref vessel.Valves[p];
                var port = vessel.Vehicle.Ports[p];

                if (!vessel.Stages[port.Stage] || valve.Length <= 0) {

                    continue;

                }

                var jet = port.Kind switch {

                    PortKind.Steer => SteerJet,
                    PortKind.Dump => DumpJet,
                    _ => BleedJet,

                };

                var live = Spurt(vessel, p, port, valve.Age, valve.Length, jet, thin);

                live |= valve.LastLength > 0 && Spurt(vessel, p, port, valve.LastAge, valve.LastLength, jet, thin);
                cover = live ? MathF.Max(cover, jet.Cover) : cover;

            }

            if (cover > 0) {

                var stage = vessel.Vehicle.Stages[vessel.LowestStage];
                var foot = vessel.Position + vessel.Rotation * new double3(0, stage.Base, 0);

                Motions.Track(vessel.Id, GasMotions.PortSource, _origin.ToLocal(foot), SpaceMath.ToFloat(vessel.Rotation * double3.UnitY), (float)stage.Radius + cover, 0, (float)stage.Data.Length);

            }

        }

    }

    // One opening of a valve: what left first is furthest out, and what left last follows it once the valve has shut.
    private bool Spurt(Vessel vessel, int index, PortSlot port, double age, double length, in PortJet jet, float thin) {

        var tail = (float)(Math.Max(age - length, 0) * jet.Speed);

        if (tail >= jet.Reach) {

            return false;

        }

        var set = Math.Max(GasSystem.SetPressure(vessel, port.Stage), 1);
        var strength = port.Kind == PortKind.Dump ? 1 : (float)Math.Clamp(vessel.Gas[port.Tank].Pressure / set, 0, 1);

        AddJet(new GasJet(vessel.Position + vessel.Rotation * port.Position, vessel.Rotation * port.Direction, (float)port.Radius * Mouth) {

            Length = jet.Reach,
            Spread = jet.Spread,
            Strength = strength * thin,
            Depth = jet.Depth,
            Albedo = vessel.Vehicle.Tanks[port.Tank].Propellant == "CH4" ? MethaneIce : OxygenIce,
            Tail = tail,
            Head = (float)(age * jet.Speed) + (float)port.Radius,
            Seed = index * 0.37f,

        });

        return true;

    }

}
